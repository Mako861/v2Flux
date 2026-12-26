using System.Globalization;
using System.Text.RegularExpressions;
using ServiceLib.Common;

namespace V2Flux.Integration;

internal static class ConfigArchiveService
{
    private const UnixFileMode ArchiveFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const string ArchiveReadme = "v2Flux generated configs (last 10 per kind).\r\nsecrets masked; raw runtime configs are not stored\r\n";
    private static int _archiveWindowsModeLogged;

    internal static void ArchiveConfig(string kind, string content, string sourceHash)
    {
        try
        {
            var dir = Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive");
            Directory.CreateDirectory(dir);
            if (OperatingSystem.IsWindows() && Interlocked.Exchange(ref _archiveWindowsModeLogged, 1) == 0)
                Logging.SaveLog("v2Flux archive: using inherited Windows ACLs.");
            TrySetArchiveMode(dir, ArchiveFileMode | UnixFileMode.UserExecute);
            var readme = Path.Combine(dir, "README.txt");
            if (!File.Exists(readme) || File.ReadAllText(readme) != ArchiveReadme)
            {
                // Older versions wrote raw copies for both cores, including latest-*.
                SanitizeLegacyArchive(dir, "config", "json");
                SanitizeLegacyArchive(dir, "configPre", "yaml");
                WriteArchiveFile(readme, ArchiveReadme);
            }
            else
            {
                TrySetArchiveMode(readme, ArchiveFileMode);
            }

            var sanitized = SanitizeArchiveContent(kind, content);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var suffix = sourceHash.Length >= 8 ? sourceHash[..8] : "unknown";
            var extension = kind == "configPre" ? "yaml" : "json";
            var name = $"{kind}-{stamp}-{suffix}.{extension}";
            WriteArchiveFile(Path.Combine(dir, name), sanitized);
            WriteArchiveFile(Path.Combine(dir, $"latest-{kind}.{extension}"), sanitized);
            var files = Directory.GetFiles(dir, $"{kind}-*.{extension}")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.CreationTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .Skip(10);
            foreach (var file in files) file.Delete();
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"v2Flux archive failed: {ex.GetType().Name}");
        }
    }

    private static void SanitizeLegacyArchive(string dir, string kind, string extension)
    {
        var latest = Path.Combine(dir, $"latest-{kind}.{extension}");
        var files = Directory.GetFiles(dir, $"{kind}-*.{extension}");
        foreach (var file in File.Exists(latest) ? files.Append(latest) : files)
        {
            TrySetArchiveMode(file, ArchiveFileMode);
            WriteArchiveFile(file, SanitizeArchiveContent(kind, File.ReadAllText(file)));
        }
    }

    private static void WriteArchiveFile(string path, string content)
    {
        File.WriteAllText(path, content);
        TrySetArchiveMode(path, ArchiveFileMode);
    }

    private static void TrySetArchiveMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"v2Flux archive permissions failed: {ex.GetType().Name}");
        }
    }

    private static readonly Regex ArchiveYamlSecretLine = new(
        """^(?<prefix>[ \t]*(?:-[ \t]+)*(?<quote>["']?)(?:password|secret|private-key|public-key|uuid|auth)\k<quote>[ \t]*:)(?=[ \t]|\r?$)""" +
        """(?<spacing>[ \t]*)(?<value>"(?:\\[^\r\n]|[^"\\\r\n])*"|'(?:''|[^'\r\n])*'|[^\r\n]*?)""" +
        """(?<suffix>[ \t]*(?:[ \t]#[^\r\n]*)?)(?=\r?$)""",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string SanitizeArchiveContent(string kind, string content)
    {
        if (kind == "configPre")
        {
            // Mihomo generation emits single-line scalar values. Keep their quoting style
            // (or add quotes for a plain scalar so the mask isn't read as an alias).
            return ArchiveYamlSecretLine.Replace(content, match => match.Groups["prefix"].Value +
                (match.Groups["spacing"].Length == 0 ? " " : match.Groups["spacing"].Value) +
                (match.Groups["value"].Value.StartsWith('"') ? "\"***\"" : "'***'") + match.Groups["suffix"].Value);
        }

        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(content);
            if (json.RootElement.ValueKind is System.Text.Json.JsonValueKind.Object or System.Text.Json.JsonValueKind.Array)
            {
                using var buffer = new MemoryStream();
                using var writer = new System.Text.Json.Utf8JsonWriter(buffer);
                WriteArchiveJson(writer, json.RootElement);
                writer.Flush();
                return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            }
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            // Invalid syntax or Unicode cannot be safely walked. Never archive the raw text.
        }
        return "{\"archive\":\"***\"}";
    }

    private static void WriteArchiveJson(System.Text.Json.Utf8JsonWriter writer, System.Text.Json.JsonElement element,
        bool keyContext = false, bool idContext = false, bool mask = false, bool headersContext = false)
    {
        switch (element.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    var name = property.Name.ToLowerInvariant();
                    var secret = name is "password" or "secret" or "privatekey" or "private-key" or "publickey" or "public-key"
                        or "auth" or "psk" or "secretkey" or "presharedkey"
                        || (keyContext && name is "key" or "pass")
                        || (idContext && name == "id");
                    // Bridge user/username identifiers are intentionally kept in the
                    // archive, but never when they are values inside a headers map.
                    var username = !headersContext && (name is "username" or "user") && property.Value.ValueKind == System.Text.Json.JsonValueKind.String;
                    writer.WritePropertyName(property.Name);
                    // Header maps (Authorization/Cookie/etc.) can carry credentials
                    // under arbitrary keys, including "user"/"username"; mask every
                    // value inside `headers`.
                    var headerContext = name == "headers";
                    WriteArchiveJson(writer, property.Value,
                        keyContext || name is "settings" or "users" or "ss" or "wireguard" or "certificates",
                        idContext || name is "settings" or "users" or "vnext" or "clients",
                        secret || headerContext || headersContext || (mask && !username),
                        headersContext || headerContext);
                }
                writer.WriteEndObject();
                break;
            case System.Text.Json.JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) WriteArchiveJson(writer, item, keyContext, idContext, mask, headersContext);
                writer.WriteEndArray();
                break;
            default:
                if (mask && element.ValueKind != System.Text.Json.JsonValueKind.Null) writer.WriteStringValue("***");
                else element.WriteTo(writer);
                break;
        }
    }

}
