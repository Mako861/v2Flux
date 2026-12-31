#nullable enable
using ServiceLib.V2Flux.Security;

namespace ServiceLib.V2Flux.Runtime;

internal sealed class CoreConfigCandidate : IDisposable
{
    private const string _tag = "CoreHandler";
    private readonly CoreConfigContext _mainContext;
    private readonly CoreConfigContext? _preContext;
    private readonly string _mainFile = Utils.GetBinConfigPath(Global.CoreConfigFileName);
    internal string PreFile { get; } = Utils.GetBinConfigPath(Global.CorePreConfigFileName);
    private string? _candidateMain;
    private string? _candidatePre;
    private ConfigRollback? _mainRollback;
    private ConfigRollback? _preRollback;
    private bool _committed;
    private bool _disposed;

    internal bool UseInMemoryMainConfig { get; }
    internal string? MainConfigContent { get; private set; }
    internal string? PreConfigContent { get; private set; }

    internal CoreConfigCandidate(CoreConfigContext main, CoreConfigContext? pre)
    {
        _mainContext = main;
        _preContext = pre;
        UseInMemoryMainConfig = main.RunCoreType == ECoreType.Xray
            && !CoreManager.ShouldRunAsSudo(main.IsTunEnabled, main.RunCoreType, Utils.IsNonWindows());
    }

    internal async Task<string?> PrepareAsync(CancellationToken token, Action checkLoad, bool skipExternalValidation = false)
    {
        var binConfigDir = Path.GetDirectoryName(_mainFile);
        if (!string.IsNullOrEmpty(binConfigDir))
        {
            FileAclHelper.EnsureOwnerOnlyDirectory(binConfigDir);
        }
        var watch = Stopwatch.StartNew();
        RetResult result;
        if (UseInMemoryMainConfig)
        {
            result = await CoreConfigHandler.GenerateClientConfig(_mainContext, fileName: null);
            MainConfigContent = result.Data?.ToString();
        }
        else
        {
            _candidateMain = ConfigRollback.CandidatePath(_mainFile);
            result = await CoreConfigHandler.GenerateClientConfig(_mainContext, _candidateMain);
            FileAclHelper.RestrictFileToCurrentUser(_candidateMain);
        }
        checkLoad();
        if (!result.Success)
        {
            var msg = result.Msg ?? ResUI.FailedGenDefaultConfiguration;
            Logging.SaveLog($"{_tag}: {_mainContext.RunCoreType} config generation failed: {msg}");
            V2FluxDiagnosticRecorder.Record("config-gen", $"{_mainContext.RunCoreType} generation failed: {msg}");
            return msg;
        }
        if (UseInMemoryMainConfig && string.IsNullOrWhiteSpace(MainConfigContent))
        {
            return ResUI.FailedGenDefaultConfiguration;
        }

        if (_preContext is not null)
        {
            _candidatePre = ConfigRollback.CandidatePath(PreFile);
            var preResult = await CoreConfigHandler.GenerateClientConfig(_preContext, _candidatePre);
            FileAclHelper.RestrictFileToCurrentUser(_candidatePre);
            PreConfigContent = preResult.Data?.ToString();
            checkLoad();
            if (!preResult.Success)
            {
                var msg = preResult.Msg ?? ResUI.FailedGenDefaultConfiguration;
                Logging.SaveLog($"{_tag}: {_preContext.RunCoreType} config generation failed: {msg}");
                V2FluxDiagnosticRecorder.Record("config-gen", $"{_preContext.RunCoreType} generation failed: {msg}");
                return msg;
            }
        }
        var generatedMs = watch.ElapsedMilliseconds;

        // Require both launch binaries, even for cores without a syntax test.
        var mainType = _mainContext.RunCoreType;
        var mainInfo = CoreInfoManager.Instance.GetCoreInfo(mainType);
        var mainSemanticKey = V2FluxHost.Plan.GetPreparedValidationKey(_mainContext.Node);
        var preSemanticKey = _preContext is not null ? V2FluxHost.Plan.GetPreparedValidationKey(_preContext.Node) : null;
        var validateMain = UseInMemoryMainConfig
            ? CoreConfigValidator.ValidateConfigContentAsync(mainType, MainConfigContent!, mainInfo, token, mainSemanticKey, skipExternalValidation)
            : CoreConfigValidator.ValidateConfigAsync(mainType, _candidateMain!, mainInfo, token, mainSemanticKey, skipExternalValidation);
        var validatePre = _preContext?.RunCoreType is { } preType
            ? CoreConfigValidator.ValidateConfigAsync(preType, _candidatePre!,
                CoreInfoManager.Instance.GetCoreInfo(preType), token, preSemanticKey, skipExternalValidation)
            : Task.FromResult<(bool Success, string? Message)>((true, null));
        var validations = await Task.WhenAll(validateMain, validatePre);
        checkLoad();
        foreach (var validation in validations)
        {
            if (!validation.Success)
            {
                return validation.Message ?? ResUI.FailedGenDefaultConfiguration;
            }
        }

        Logging.SaveLog($"{_tag}: startup generate {generatedMs} ms, validate {watch.ElapsedMilliseconds - generatedMs} ms");
        return null;
    }

    internal void Backup()
    {
        if (!UseInMemoryMainConfig)
        {
            _mainRollback = new ConfigRollback(_mainFile);
        }
        if (_candidatePre is not null) _preRollback = new ConfigRollback(PreFile);
    }

    internal void Install(bool installPreFile = true)
    {
        if (UseInMemoryMainConfig)
        {
            // Never keep raw Xray secrets on disk; clean up legacy config.json if present.
            DeleteRuntimeFile(_mainFile);
        }
        else
        {
            _mainRollback!.InstallCandidate(_candidateMain!);
        }
        if (installPreFile && _candidatePre is not null) _preRollback!.InstallCandidate(_candidatePre);
    }

    internal bool Restore()
    {
        var mainRestored = UseInMemoryMainConfig || _mainRollback?.Restore() == true;
        if (!mainRestored)
            Logging.SaveLog($"{_tag}: hot-switch rollback could not restore Xray config");

        var preRestored = _preRollback?.Restore() ?? true;
        if (!preRestored)
            Logging.SaveLog($"{_tag}: hot-switch rollback could not restore Mihomo config file");

        return mainRestored && preRestored;
    }

    internal static void DeleteRuntimeFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: could not delete runtime config file: {ex.GetType().Name}");
        }
    }

    internal void DeletePreFileIfExists() => DeleteRuntimeFile(PreFile);

    internal void Commit() => _committed = true;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            _preRollback?.Finish(_committed);
        }
        finally
        {
            try
            {
                _mainRollback?.Finish(_committed);
            }
            finally
            {
                ConfigRollback.DeleteTemporaryConfig(_candidateMain, "candidate");
                ConfigRollback.DeleteTemporaryConfig(_candidatePre, "candidate");
            }
        }
    }
}
