using System.Globalization;
using System.Text;
using ServiceLib.Common;
using ServiceLib.V2Flux.Security;

namespace V2Flux.Integration;

internal static class ConfigArchiveService
{
    private const string ArchiveReadme = "v2Flux generated configs (last 10 per kind).\r\nsecrets, IPs and domains masked; raw runtime configs are not stored\r\n";
    private static readonly object ArchiveSync = new();
    private static string? _migratedArchiveDir;
    private static int _archiveWindowsModeLogged;

    private static readonly ArchiveQueue Writer = new(WriteSnapshot, SanitizeArchiveContent);

    internal static void ArchiveConfig(string kind, string content, string sourceHash)
    {
        try
        {
            Writer.Submit(kind, content, sourceHash);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"v2Flux archive preparation failed: {ex.GetType().Name}");
        }
    }

    internal static Task WaitForArchiveIdleAsync() => Writer.WaitForIdleAsync();

    // One pending snapshot per kind. Sanitization and disk I/O run on a background
    // thread so callers (including core startup) never block on regex/JSON masking.
    internal sealed class ArchiveQueue(Action<string, string, string> write, Func<string, string, string>? transform = null)
    {
        private readonly Queue<string> _order = new();
        private readonly Dictionary<string, (string Text, string Hash)> _pending = new();
        private bool _writing;
        private Task _drainTask = Task.CompletedTask;

        internal void Submit(string kind, string content, string hash)
        {
            if (kind is not ("config" or "configPre")) throw new ArgumentOutOfRangeException(nameof(kind));
            lock (_order)
            {
                if (!_pending.ContainsKey(kind)) _order.Enqueue(kind);
                _pending[kind] = (content, hash);
                if (_writing) return;
                _writing = true;
                _drainTask = Task.Run(DrainLoop);
            }
        }

        internal Task WaitForIdleAsync()
        {
            lock (_order)
            {
                return _drainTask;
            }
        }

        private void DrainLoop()
        {
            while (true)
            {
                string kind;
                string content;
                string hash;
                lock (_order)
                {
                    if (_order.Count == 0)
                    {
                        _writing = false;
                        return;
                    }
                    kind = _order.Dequeue();
                    (content, hash) = _pending[kind];
                    _pending.Remove(kind);
                }

                try
                {
                    var sanitized = transform is null ? content : transform(kind, content);
                    write(kind, sanitized, hash);
                }
                catch (Exception ex) { Logging.SaveLog($"v2Flux archive failed: {ex.GetType().Name}"); }
            }
        }
    }

    private static void WriteSnapshot(string kind, string sanitized, string sourceHash)
    {
        lock (ArchiveSync)
        {
            var dir = Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive");
            EnsureArchiveReadyUnderLock(dir);

            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var suffix = sourceHash.Length >= 8 ? sourceHash[..8] : "unknown";
            var extension = kind == "configPre" ? "yaml" : "json";
            var name = $"{kind}-{stamp}-{suffix}.{extension}";
            WriteArchiveFile(Path.Combine(dir, name), sanitized);
            WriteArchiveFile(Path.Combine(dir, $"latest-{kind}.{extension}"), sanitized);

            var files = Directory.GetFiles(dir, $"{kind}-*.{extension}")
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                .Skip(10);
            foreach (var file in files)
            {
                File.Delete(file);
            }
        }
    }

    internal static void EnsureArchiveSanitized(string? archiveDir = null)
    {
        lock (ArchiveSync)
        {
            var dir = archiveDir ?? Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive");
            if (!Directory.Exists(dir))
            {
                return;
            }
            EnsureArchiveReadyUnderLock(dir);
        }
    }

    private static void EnsureArchiveReadyUnderLock(string dir)
    {
        FileAclHelper.EnsureOwnerOnlyDirectory(dir);
        if (OperatingSystem.IsWindows() && Interlocked.Exchange(ref _archiveWindowsModeLogged, 1) == 0)
        {
            Logging.SaveLog("v2Flux archive: using restricted Windows ACLs.");
        }

        var normalizedDir = Path.GetFullPath(dir);
        if (string.Equals(_migratedArchiveDir, normalizedDir, StringComparison.Ordinal))
        {
            return;
        }

        var readme = Path.Combine(dir, "README.txt");
        if (!File.Exists(readme) || File.ReadAllText(readme) != ArchiveReadme)
        {
            // Older versions stored raw credentials, shortIds, IPs, or domains.
            SanitizeLegacyArchive(dir, "config", "json");
            SanitizeLegacyArchive(dir, "configPre", "yaml");
            WriteArchiveFile(readme, ArchiveReadme);
        }
        else
        {
            FileAclHelper.RestrictFileToCurrentUser(readme);
        }
        _migratedArchiveDir = normalizedDir;
    }

    private static void SanitizeLegacyArchive(string dir, string kind, string extension)
    {
        var latest = Path.Combine(dir, $"latest-{kind}.{extension}");
        var files = Directory.GetFiles(dir, $"{kind}-*.{extension}");
        foreach (var file in File.Exists(latest) ? files.Append(latest) : files)
        {
            FileAclHelper.RestrictFileToCurrentUser(file);
            WriteArchiveFile(file, SanitizeArchiveContent(kind, File.ReadAllText(file)));
        }
    }

    private static void WriteArchiveFile(string path, string content)
    {
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        try
        {
            FileAclHelper.WriteAllBytesOwnerOnly(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
            FileAclHelper.RestrictFileToCurrentUser(path);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception cleanup) { Logging.SaveLog($"v2Flux archive cleanup failed: {cleanup.GetType().Name}"); }
            throw;
        }
    }

    internal static string SanitizeArchiveContent(string kind, string content)
        => kind == "configPre"
            ? ConfigSecretMasker.MaskYaml(content, maskNetworkIdentifiers: true)
            : ConfigSecretMasker.MaskJsonForArchive(content);
}
