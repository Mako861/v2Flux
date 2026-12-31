#nullable enable
namespace ServiceLib.V2Flux.Runtime;

internal static class CoreConfigValidator
{
    private const string _tag = "CoreHandler";
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _validatedConfigs = new();

    private static string BuildValidationKeyForContent(ECoreType coreType, string configContent, string exe)
    {
        try
        {
            var configHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(configContent)));
            return BuildValidationKeyCore(coreType, configHash, exe);
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux config validation cache unavailable: {ex.GetType().Name}");
            return string.Empty;
        }
    }

    private static string BuildValidationKey(ECoreType coreType, string configFile, string exe)
    {
        try
        {
            var configHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(configFile)));
            return BuildValidationKeyCore(coreType, configHash, exe);
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux config validation cache unavailable: {ex.GetType().Name}");
            return string.Empty;
        }
    }

    internal static string BuildValidationKeyCore(ECoreType coreType, string configHash, string exe)
    {
        var exeInfo = new FileInfo(exe);
        // Validation may load external geo assets; invalidate the cache when
        // they change even if the config and the core binary did not.
        var assetFingerprint = string.Concat(
            new[] { "geoip.dat", "geosite.dat", "geoip.db", "geosite.db" }
                .Select(name =>
                {
                    try
                    {
                        var path = Utils.GetBinPath(name);
                        if (!File.Exists(path))
                        {
                            return string.Empty;
                        }
                        var info = new FileInfo(path);
                        return $"{info.Length}:{info.LastWriteTimeUtc.Ticks};";
                    }
                    catch (Exception ex)
                    {
                        ServiceLib.Common.Logging.SaveLog($"v2Flux asset fingerprint unavailable: {ex.GetType().Name}");
                        return string.Empty;
                    }
                }));
        return $"{coreType}|{configHash}|{exeInfo.Length}|{exeInfo.LastWriteTimeUtc.Ticks}|{assetFingerprint}";
    }

    internal static async Task<(bool Success, string? Message)> ValidateConfigContentAsync(
        ECoreType coreType, string configContent, CoreInfo? info, CancellationToken token, string? semanticKey = null, bool skipProcessCheck = false)
    {
        token.ThrowIfCancellationRequested();
        var exe = info?.CoreExes is { Count: > 0 } ? CoreInfoManager.Instance.GetCoreExecFile(info, out _) : null;
        if (!File.Exists(exe))
        {
            Logging.SaveLog($"{_tag}: {coreType} binary not found; reload rejected");
            V2FluxDiagnosticRecorder.RecordValidationFailure(coreType.ToString(), null, ["binary not found"]);
            return (false, $"Не найден исполняемый файл {coreType}. Установите ядро и повторите загрузку (работающее подключение не остановлено).");
        }
        if (string.IsNullOrWhiteSpace(configContent))
        {
            Logging.SaveLog($"{_tag}: {coreType} config content is empty; reload rejected");
            V2FluxDiagnosticRecorder.RecordValidationFailure(coreType.ToString(), null, ["config content is empty"]);
            return (false, $"Конфигурация {coreType} пуста (работающее подключение не остановлено).");
        }
        if (coreType != ECoreType.Xray || skipProcessCheck)
        {
            return (true, null);
        }

        var cacheKey = !string.IsNullOrWhiteSpace(semanticKey)
            ? TryBuildSemanticValidationKey(coreType, semanticKey, exe!)
            : BuildValidationKeyForContent(coreType, configContent, exe!);
        var env = info?.Environment ?? new Dictionary<string, string?>();
        return await RunValidationProcessAsync(
            coreType,
            exe!,
            ["run", "-test", "-c", "stdin:"],
            env,
            cacheKey,
            configContent,
            token);
    }

    internal static async Task<(bool Success, string? Message)> ValidateConfigAsync(
        ECoreType coreType, string configFile, CoreInfo? info, CancellationToken token, string? semanticKey = null, bool skipProcessCheck = false)
    {
        token.ThrowIfCancellationRequested();
        var exe = info?.CoreExes is { Count: > 0 } ? CoreInfoManager.Instance.GetCoreExecFile(info, out _) : null;
        if (!File.Exists(exe))
        {
            Logging.SaveLog($"{_tag}: {coreType} binary not found; reload rejected");
            V2FluxDiagnosticRecorder.RecordValidationFailure(coreType.ToString(), null, ["binary not found"]);
            return (false, $"Не найден исполняемый файл {coreType}. Установите ядро и повторите загрузку (работающее подключение не остановлено).");
        }
        if (!File.Exists(configFile))
        {
            Logging.SaveLog($"{_tag}: {coreType} config file was not created; reload rejected");
            V2FluxDiagnosticRecorder.RecordValidationFailure(coreType.ToString(), null, ["config file was not created"]);
            return (false, $"Файл конфигурации {coreType} не был создан (работающее подключение не остановлено).");
        }
        if (coreType is not (ECoreType.Xray or ECoreType.mihomo) || skipProcessCheck)
        {
            return (true, null);
        }

        var cacheKey = !string.IsNullOrWhiteSpace(semanticKey)
            ? TryBuildSemanticValidationKey(coreType, semanticKey, exe!)
            : BuildValidationKey(coreType, configFile, exe!);
        var args = coreType == ECoreType.mihomo
            ? new[] { "-t", "-f", configFile, "-d", Utils.GetBinPath("") }
            : new[] { "run", "-test", "-c", configFile };
        var env = info?.Environment ?? new Dictionary<string, string?>();
        return await RunValidationProcessAsync(coreType, exe!, args, env, cacheKey, stdinContent: null, token);
    }

    internal static string TryBuildSemanticValidationKey(ECoreType coreType, string semanticKey, string exe)
    {
        try
        {
            return BuildValidationKeyCore(coreType, $"semantic:{semanticKey}", exe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Logging.SaveLog($"{_tag}: semantic validation key fallback (no cache): {ex.GetType().Name}");
            return string.Empty;
        }
    }

    private static async Task<(bool Success, string? Message)> RunValidationProcessAsync(
        ECoreType coreType,
        string exe,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string?> env,
        string cacheKey,
        string? stdinContent,
        CancellationToken token)
    {
        if (cacheKey.Length > 0 && _validatedConfigs.ContainsKey(cacheKey))
        {
            return (true, null);
        }

        string? failureHint = null;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Utils.GetBinConfigPath(),
                RedirectStandardInput = stdinContent is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = stdinContent is not null ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) : null,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in args) startInfo.ArgumentList.Add(arg);
            foreach (var (key, value) in env) startInfo.Environment[key] = value;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            token.ThrowIfCancellationRequested();

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Validator did not start.");
            // Process.StandardInput is a synchronous OS pipe; kill the child on
            // timeout/cancellation so the read end closes and unblocks WriteAsync.
            using var killRegistration = timeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* Best-effort kill on validation timeout/cancel. */ }
            });
            // Start reading stdout/stderr before writing stdin to avoid pipe deadlocks.
            var stdoutTask = ReadBoundedLinesAsync(process.StandardOutput, 25, 4096, timeout.Token);
            var stderrTask = ReadBoundedLinesAsync(process.StandardError, 25, 4096, timeout.Token);
            try
            {
                if (stdinContent is not null)
                {
                    try
                    {
                        await process.StandardInput.WriteAsync(stdinContent.AsMemory(), timeout.Token);
                        await process.StandardInput.FlushAsync(timeout.Token);
                        process.StandardInput.Close();
                    }
                    catch (IOException)
                    {
                        if (timeout.IsCancellationRequested)
                        {
                            throw new OperationCanceledException(timeout.Token);
                        }
                        // Child exited early (Broken pipe / pipe ended) while rejecting the config;
                        // continue to WaitForExitAsync so stderr/stdout diagnostics are collected.
                    }
                }

                // Cancellation must not wait on a pipe read until the child exits.
                await process.WaitForExitAsync(timeout.Token);
                var stdoutLines = await stdoutTask.WaitAsync(timeout.Token);
                var stderrLines = await stderrTask.WaitAsync(timeout.Token);
                if (process.ExitCode == 0)
                {
                    if (cacheKey.Length > 0)
                    {
                        if (_validatedConfigs.Count > 64) _validatedConfigs.Clear();
                        _validatedConfigs.TryAdd(cacheKey, 0);
                    }
                    V2FluxDiagnosticRecorder.RecordValidationSuccess(coreType.ToString());
                    return (true, null);
                }

                Logging.SaveLog($"{_tag}: {coreType} config validation failed (exit {process.ExitCode})");
                var lines = stderrLines.Concat(stdoutLines).Take(25).ToList();
                V2FluxDiagnosticRecorder.RecordValidationFailure(coreType.ToString(), process.ExitCode, lines);
                if (lines.Count == 0)
                {
                    Logging.SaveLog($"{_tag}: {coreType} validator produced no output");
                }
                else
                {
                    var lastLine = lines[^1];
                    failureHint = lastLine.Length > 160 ? lastLine[..160] + "…" : lastLine;
                    foreach (var line in lines)
                    {
                        Logging.SaveLog($"{_tag}: {coreType} validator: {line}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    using var exitCts = new CancellationTokenSource(1000);
                    await process.WaitForExitAsync(exitCts.Token);
                }
                catch (Exception ex)
                {
                    Logging.SaveLog($"{_tag}: could not stop {coreType} validator: {ex.GetType().Name}");
                }
                token.ThrowIfCancellationRequested();
                Logging.SaveLog($"{_tag}: {coreType} config validation timed out");
                V2FluxDiagnosticRecorder.RecordValidationFailure(coreType.ToString(), null, ["validation timed out after 30s"]);
            }
            finally
            {
                // Always observe pipe-reader tasks before disposing the process handle.
                using var drainCts = new CancellationTokenSource(250);
                try
                {
                    await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(drainCts.Token);
                }
                catch
                {
                    // Best-effort drain after timeout/cancellation.
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logging.SaveLog($"{_tag}: {coreType} config validation failed: {ex.GetType().Name}: {ex.Message}");
            V2FluxDiagnosticRecorder.RecordValidationFailure(coreType.ToString(), null, [$"{ex.GetType().Name}: {ex.Message}"]);
        }

        var guidance = coreType == ECoreType.mihomo
            ? "Проверьте пользовательские правила и обновите подписку"
            : "Проверьте профиль и настройки ядра";
        var hintSuffix = string.IsNullOrWhiteSpace(failureHint) ? string.Empty : $" Причина: {failureHint}";
        return (false, $"Конфигурация {coreType} не прошла проверку.{hintSuffix} {guidance} (работающее подключение не остановлено).");
    }

    internal static async Task<List<string>> ReadBoundedLinesAsync(
        StreamReader reader, int maxLines, int maxChars, CancellationToken token)
    {
        var lines = new List<string>();
        var totalChars = 0;
        try
        {
            while (await reader.ReadLineAsync(token) is { } rawLine)
            {
                if (lines.Count >= maxLines || totalChars >= maxChars)
                {
                    continue; // Drain remaining output so the child process cannot block on a full pipe.
                }
                var line = rawLine.Trim();
                if (line.Length == 0)
                {
                    continue;
                }
                var remaining = maxChars - totalChars;
                if (line.Length > remaining)
                {
                    line = line[..remaining];
                }
                lines.Add(line);
                totalChars += line.Length;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Return the output collected before the drain deadline.
        }
        return lines;
    }
}
