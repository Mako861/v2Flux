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

    internal CoreConfigCandidate(CoreConfigContext main, CoreConfigContext? pre)
    {
        _mainContext = main;
        _preContext = pre;
    }

    internal async Task<string?> PrepareAsync(CancellationToken token, Action checkLoad)
    {
        var watch = Stopwatch.StartNew();
        _candidateMain = ConfigRollback.CandidatePath(_mainFile);
        var result = await CoreConfigHandler.GenerateClientConfig(_mainContext, _candidateMain);
        checkLoad();
        if (!result.Success) return result.Msg ?? ResUI.FailedGenDefaultConfiguration;

        if (_preContext is not null)
        {
            _candidatePre = ConfigRollback.CandidatePath(PreFile);
            var preResult = await CoreConfigHandler.GenerateClientConfig(_preContext, _candidatePre);
            checkLoad();
            if (!preResult.Success) return preResult.Msg ?? ResUI.FailedGenDefaultConfiguration;
        }
        var generatedMs = watch.ElapsedMilliseconds;

        // Require both launch binaries, even for cores without a syntax test.
        var mainType = _mainContext.RunCoreType;
        var validateMain = CoreConfigValidator.ValidateConfigAsync(mainType, _candidateMain,
            CoreInfoManager.Instance.GetCoreInfo(mainType), token);
        var validatePre = _preContext?.RunCoreType is { } preType
            ? CoreConfigValidator.ValidateConfigAsync(preType, _candidatePre!,
                CoreInfoManager.Instance.GetCoreInfo(preType), token)
            : Task.FromResult<(bool Success, string? Message)>((true, null));
        var validations = await Task.WhenAll(validateMain, validatePre);
        checkLoad();
        foreach (var validation in validations)
        {
            if (!validation.Success) return validation.Message ?? ResUI.FailedGenDefaultConfiguration;
        }

        Logging.SaveLog($"{_tag}: startup generate {generatedMs} ms, validate {watch.ElapsedMilliseconds - generatedMs} ms");
        return null;
    }

    internal void Backup()
    {
        _mainRollback = new ConfigRollback(_mainFile);
        if (_candidatePre is not null) _preRollback = new ConfigRollback(PreFile);
    }

    internal void Install()
    {
        _mainRollback!.InstallCandidate(_candidateMain!);
        if (_candidatePre is not null) _preRollback!.InstallCandidate(_candidatePre);
    }

    internal bool Restore()
    {
        var mainRestored = _mainRollback?.Restore() == true;
        if (!mainRestored)
            Logging.SaveLog($"{_tag}: hot-switch rollback could not restore Xray config");

        var preRestored = _preRollback?.Restore() ?? true;
        if (!preRestored)
            Logging.SaveLog($"{_tag}: hot-switch rollback could not restore Mihomo config file");

        return mainRestored && preRestored;
    }

    internal void Commit() => _committed = true;

    public void Dispose()
    {
        if (_disposed) return;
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
