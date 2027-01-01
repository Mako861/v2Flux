#nullable enable
using System.IO.Compression;

namespace ServiceLib.V2Flux.Application;

/// <summary>
/// Validates and stages a local v2Flux release ZIP archive so it can be applied
/// through the exact same AmazTool upgrade pipeline as a GitHub release update.
/// </summary>
public static class LocalGuiArchiveUpdate
{
    public const string LocalArchivePrefix = "v2flux-local-update-";
    public const string GitHubArchivePrefix = "v2flux-github-update-";
    private const string LastArchiveMarkerName = ".last-update-archive";
    private const long MaxExpandedBytes = 8L * 1024 * 1024 * 1024;
    private const int MaxEntries = 100_000;
    public sealed record ValidationResult(bool IsValid, string? ErrorMessage);

    private static readonly HashSet<string> RecognizedExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "v2Flux.exe",
        "v2Flux.dll",
        "v2Flux",
        "v2rayN.exe"
    };

    public static ValidationResult ValidateArchive(string? archivePath)
        => ValidateArchive(archivePath, MaxExpandedBytes);

    internal static ValidationResult ValidateArchive(string? archivePath, long maxExpandedBytes)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
        {
            return new(false, "Выбранный ZIP-архив не найден.");
        }

        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            if (archive.Entries.Count == 0)
            {
                return new(false, "Выбранный ZIP-архив пуст.");
            }
            if (archive.Entries.Count > MaxEntries)
            {
                return new(false, "Архив содержит слишком много файлов.");
            }

            var hasPayload = false;
            long expandedBytes = 0;
            var buffer = new byte[81920];
            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (IsUnsafeEntryPath(normalized))
                {
                    return new(false, $"Архив содержит небезопасный путь: {entry.FullName}");
                }
                if (IsSymbolicLink(entry))
                {
                    return new(false, $"Архив содержит ссылку, извлечение которой запрещено: {entry.FullName}");
                }
                if (entry.Length < 0 || entry.Length > maxExpandedBytes - expandedBytes)
                {
                    return new(false, "Размер распакованных файлов превышает допустимый предел.");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                // Verify actual decompressed byte count rather than trusting only the ZIP header length.
                using (var stream = entry.Open())
                {
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (read > maxExpandedBytes - expandedBytes)
                        {
                            return new(false, "Размер распакованных файлов превышает допустимый предел.");
                        }
                        expandedBytes += read;
                    }
                }

                var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length is 1 or 2 && RecognizedExecutableNames.Contains(entry.Name))
                {
                    hasPayload = true;
                }
            }

            if (!hasPayload)
            {
                return new(false, "В архиве не найдены файлы сборки v2Flux (v2Flux.exe / v2Flux.dll).");
            }

            return new(true, null);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new(false, $"Не удалось прочитать ZIP-архив: {ex.Message}");
        }
    }

    public static void RecordLaunchedArchive(string tempDirectory, string archivePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(tempDirectory) || string.IsNullOrWhiteSpace(archivePath))
            {
                return;
            }
            var fileName = Path.GetFileName(archivePath);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return;
            }
            Directory.CreateDirectory(tempDirectory);
            File.WriteAllText(Path.Combine(tempDirectory, LastArchiveMarkerName), fileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logging.SaveLog("LocalGuiArchiveUpdate.RecordLaunchedArchive", ex);
        }
    }

    public static int CleanupUpdateArchives(string tempDirectory, string? keepArchivePath = null, TimeSpan? minAge = null)
    {
        if (string.IsNullOrWhiteSpace(tempDirectory) || !Directory.Exists(tempDirectory))
        {
            return 0;
        }

        var deleted = 0;
        var keepFull = string.IsNullOrWhiteSpace(keepArchivePath) ? null : Path.GetFullPath(keepArchivePath);
        var thresholdUtc = DateTime.UtcNow - (minAge ?? TimeSpan.FromMinutes(1));
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var markerPath = Path.Combine(tempDirectory, LastArchiveMarkerName);
        if (File.Exists(markerPath))
        {
            try
            {
                var recorded = File.ReadAllText(markerPath).Trim();
                if (!string.IsNullOrEmpty(recorded)
                    && recorded.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Path.GetFileName(recorded), recorded, StringComparison.Ordinal))
                {
                    var recordedPath = Path.GetFullPath(Path.Combine(tempDirectory, recorded));
                    if (!string.Equals(recordedPath, keepFull, pathComparison))
                    {
                        if (TryDeleteFile(recordedPath))
                        {
                            deleted++;
                            TryDeleteFile(markerPath);
                        }
                        else if (!File.Exists(recordedPath))
                        {
                            TryDeleteFile(markerPath);
                        }
                    }
                }
                else
                {
                    TryDeleteFile(markerPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logging.SaveLog("LocalGuiArchiveUpdate.CleanupMarker", ex);
            }
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(tempDirectory, "*.zip", SearchOption.TopDirectoryOnly))
            {
                var full = Path.GetFullPath(file);
                if (string.Equals(full, keepFull, pathComparison))
                {
                    continue;
                }
                var name = Path.GetFileName(file);
                if (!IsUpdateArchiveFileName(name))
                {
                    continue;
                }
                try
                {
                    if (minAge != TimeSpan.Zero && File.GetLastWriteTimeUtc(file) > thresholdUtc)
                    {
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if (TryDeleteFile(file))
                {
                    deleted++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logging.SaveLog("LocalGuiArchiveUpdate.CleanupUpdateArchives", ex);
        }

        return deleted;
    }

    private static bool IsUpdateArchiveFileName(string fileName)
    {
        if (fileName.StartsWith(LocalArchivePrefix, StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith(GitHubArchivePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return Guid.TryParseExact(stem, "N", out _) || Guid.TryParseExact(stem, "D", out _);
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task<string> StageArchiveAsync(string sourceArchivePath, string tempDirectory, CancellationToken ct = default)
    {
        Directory.CreateDirectory(tempDirectory);
        CleanupUpdateArchives(tempDirectory, keepArchivePath: sourceArchivePath, minAge: TimeSpan.Zero);
        var stagedPath = Path.Combine(tempDirectory, $"{LocalArchivePrefix}{Guid.NewGuid():N}.zip");
        var created = false;
        try
        {
            await using var source = new FileStream(sourceArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using var destination = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            created = true;
            await source.CopyToAsync(destination, ct).ConfigureAwait(false);
            return stagedPath;
        }
        catch
        {
            try { if (created) File.Delete(stagedPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logging.SaveLog($"Staged update cleanup failed: {ex.GetType().Name}");
            }
            throw;
        }
    }

    private static bool IsUnsafeEntryPath(string normalizedPath)
    {
        if (Path.IsPathRooted(normalizedPath) || normalizedPath.StartsWith('/'))
        {
            return true;
        }
        if (normalizedPath.Length >= 2 && char.IsAsciiLetter(normalizedPath[0]) && normalizedPath[1] == ':')
        {
            return true;
        }
        foreach (var segment in normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsSymbolicLink(ZipArchiveEntry entry)
        => ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000;
}
