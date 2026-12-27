using System.IO.Compression;

namespace ServiceLib.V2Flux.Application;

/// <summary>
/// Validates and stages a local v2Flux release ZIP archive so it can be applied
/// through the exact same AmazTool upgrade pipeline as a GitHub release update.
/// </summary>
public static class LocalGuiArchiveUpdate
{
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
            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (IsUnsafeEntryPath(normalized))
                {
                    return new(false, $"Архив содержит небезопасный путь: {entry.FullName}");
                }
                if (entry.Length < 0 || entry.Length > maxExpandedBytes - expandedBytes)
                {
                    return new(false, "Размер распакованных файлов превышает допустимый предел.");
                }
                expandedBytes += entry.Length;
                if (IsSymbolicLink(entry))
                {
                    return new(false, $"Архив содержит ссылку, извлечение которой запрещено: {entry.FullName}");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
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

    public static async Task<string> StageArchiveAsync(string sourceArchivePath, string tempDirectory, CancellationToken ct = default)
    {
        Directory.CreateDirectory(tempDirectory);
        var stagedPath = Path.Combine(tempDirectory, $"v2flux-local-update-{Guid.NewGuid():N}.zip");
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
