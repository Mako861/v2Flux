namespace ServiceLib.V2Flux.Runtime;

internal static class CoreConfigValidator
{
    private const string _tag = "CoreHandler";
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _validatedConfigs = new();

    private static string BuildValidationKey(ECoreType coreType, string configFile, string exe)
    {
        try
        {
            var configHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(configFile)));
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
                            if (!File.Exists(path)) return string.Empty;
                            var info = new FileInfo(path);
                            return $"{info.Length}:{info.LastWriteTimeUtc.Ticks};";
                        }
                        catch
                        {
                            return string.Empty;
                        }
                    }));
            return $"{coreType}|{configHash}|{exeInfo.Length}|{exeInfo.LastWriteTimeUtc.Ticks}|{assetFingerprint}";
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static async Task<(bool Success, string? Message)> ValidateConfigAsync(
        ECoreType coreType, string configFile, CoreInfo? info, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var exe = info?.CoreExes is { Count: > 0 } ? CoreInfoManager.Instance.GetCoreExecFile(info, out _) : null;
            if (!File.Exists(exe))
            {
                Logging.SaveLog($"{_tag}: {coreType} binary not found; reload rejected");
                return (false, $"Не найден исполняемый файл {coreType}. Установите ядро и повторите загрузку (работающее подключение не остановлено).");
            }
            if (!File.Exists(configFile))
            {
                Logging.SaveLog($"{_tag}: {coreType} config file was not created; reload rejected");
                return (false, $"Файл конфигурации {coreType} не был создан (работающее подключение не остановлено).");
            }
            if (coreType is not (ECoreType.Xray or ECoreType.mihomo)) return (true, null);

            var startInfo = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Utils.GetBinConfigPath(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            var cacheKey = BuildValidationKey(coreType, configFile, exe);
            if (cacheKey.Length > 0 && _validatedConfigs.ContainsKey(cacheKey))
            {
                return (true, null);
            }

            var args = coreType == ECoreType.mihomo
                ? new[] { "-t", "-f", configFile, "-d", Utils.GetBinPath("") }
                : new[] { "run", "-test", "-c", configFile };
            foreach (var arg in args) startInfo.ArgumentList.Add(arg);
            foreach (var (key, value) in info!.Environment) startInfo.Environment[key] = value;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            token.ThrowIfCancellationRequested();
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Validator did not start.");
            try
            {
                var stdoutTask = ReadBoundedLinesAsync(process.StandardOutput, 25, 4096, timeout.Token);
                var stderrTask = ReadBoundedLinesAsync(process.StandardError, 25, 4096, timeout.Token);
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
                    return (true, null);
                }
                Logging.SaveLog($"{_tag}: {coreType} config validation failed (exit {process.ExitCode})");
                var lines = stderrLines.Concat(stdoutLines).Take(25).ToList();
                if (lines.Count == 0)
                {
                    Logging.SaveLog($"{_tag}: {coreType} validator produced no output");
                }
                else
                {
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
                    process.WaitForExit(1000);
                }
                catch (Exception ex)
                {
                    Logging.SaveLog($"{_tag}: could not stop {coreType} validator: {ex.GetType().Name}");
                }
                token.ThrowIfCancellationRequested();
                Logging.SaveLog($"{_tag}: {coreType} config validation timed out");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logging.SaveLog($"{_tag}: {coreType} config validation failed: {ex.GetType().Name}: {ex.Message}");
        }
        var guidance = coreType == ECoreType.mihomo
            ? "Проверьте пользовательские правила и обновите подписку"
            : "Проверьте профиль и настройки ядра";
        return (false, $"Конфигурация {coreType} не прошла проверку. {guidance} (работающее подключение не остановлено).");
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
        }
        return lines;
    }
}
