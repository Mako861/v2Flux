using System.IO.Compression;

namespace ServiceLib.V2Flux.Application;

/// <summary>
/// Validates and stages a local v2Flux release ZIP archive so it can be applied
/// through the exact same AmazTool upgrade pipeline as a GitHub release update.
/// </summary>
public static class LocalGuiArchiveUpdate
{
    public sealed record ValidationResult(bool IsValid, string? ErrorMessage);

    private static readonly HashSet<string> RecognizedExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "v2Flux.exe",
        "v2Flux.dll",
        "v2Flux",
        "v2rayN.exe"
    };

    public static ValidationResult ValidateArchive(string? archivePath)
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

            var hasPayload = false;
            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (IsUnsafeEntryPath(normalized))
                {
                    return new(false, $"Архив содержит небезопасный путь: {entry.FullName}");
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
        await using var source = new FileStream(sourceArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var destination = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, ct).ConfigureAwait(false);
        return stagedPath;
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
}
