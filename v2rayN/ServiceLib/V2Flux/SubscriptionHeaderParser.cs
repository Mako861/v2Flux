#nullable enable
using System.Globalization;
using System.Text;

namespace ServiceLib.V2Flux;

public sealed class SubHeaderMetadata
{
    public string? ProfileTitle { get; set; }
    public string? Announce { get; set; }
    public string? WebPageUrl { get; set; }
    public string? SupportUrl { get; set; }
    public long UploadBytes { get; set; }
    public long DownloadBytes { get; set; }
    public long TotalBytes { get; set; }
    public long ExpireUnixSeconds { get; set; }
    public bool HasUserInfo { get; set; }
    public int? UpdateIntervalHours { get; set; }
}

/// <summary>
/// Parses subscription HTTP metadata headers (e.g. Profile-Title, Announce,
/// Subscription-Userinfo, Profile-Web-Page-Url, Support-Url, Profile-Update-Interval).
/// Explicitly ignores Xray-Tun-Mtu (unsupported by client policy).
/// </summary>
public static class SubscriptionHeaderParser
{
    public static SubHeaderMetadata Parse(IEnumerable<KeyValuePair<string, string>> headers)
    {
        var meta = new SubHeaderMetadata();

        foreach (var kv in headers)
        {
            var key = kv.Key?.Trim();
            var value = kv.Value?.Trim();
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (key.Equals("Xray-Tun-Mtu", StringComparison.OrdinalIgnoreCase))
            {
                // Intentionally ignored per client policy.
                continue;
            }

            if (key.Equals("Profile-Title", StringComparison.OrdinalIgnoreCase))
            {
                meta.ProfileTitle = DecodeMaybeBase64(value);
            }
            else if (key.Equals("Announce", StringComparison.OrdinalIgnoreCase))
            {
                meta.Announce = DecodeMaybeBase64(value);
            }
            else if (key.Equals("Profile-Web-Page-Url", StringComparison.OrdinalIgnoreCase))
            {
                meta.WebPageUrl = value;
            }
            else if (key.Equals("Support-Url", StringComparison.OrdinalIgnoreCase))
            {
                meta.SupportUrl = value;
            }
            else if (key.Equals("Profile-Update-Interval", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) && hours > 0)
                {
                    meta.UpdateIntervalHours = hours;
                }
            }
            else if (key.Equals("Subscription-Userinfo", StringComparison.OrdinalIgnoreCase))
            {
                ParseUserInfo(value, meta);
            }
        }

        return meta;
    }

    public static bool HasAnyData(SubHeaderMetadata? meta)
        => meta is not null && (
            !string.IsNullOrWhiteSpace(meta.ProfileTitle)
            || !string.IsNullOrWhiteSpace(meta.Announce)
            || !string.IsNullOrWhiteSpace(meta.WebPageUrl)
            || !string.IsNullOrWhiteSpace(meta.SupportUrl)
            || meta.TotalBytes > 0
            || meta.ExpireUnixSeconds > 0
            || meta.HasUserInfo
            || meta.UploadBytes > 0
            || meta.DownloadBytes > 0
            || meta.UpdateIntervalHours is > 0);

    public static bool HasTrafficInfo(SubHeaderMetadata? meta)
        => meta is not null && (
            meta.HasUserInfo
            || meta.TotalBytes > 0
            || meta.UploadBytes > 0
            || meta.DownloadBytes > 0);

    public static string FormatBytes(long bytes, string unitB, string unitKb, string unitMb, string unitGb, string unitTb)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }
        if (bytes < 1024L)
        {
            return $"{bytes} {unitB}";
        }
        if (bytes < 1024L * 1024L)
        {
            return $"{(bytes / 1024d).ToString("0.#", CultureInfo.InvariantCulture)} {unitKb}";
        }
        if (bytes < 1024L * 1024L * 1024L)
        {
            return $"{(bytes / (1024d * 1024d)).ToString("0.#", CultureInfo.InvariantCulture)} {unitMb}";
        }
        if (bytes < 1024L * 1024L * 1024L * 1024L)
        {
            return $"{(bytes / (1024d * 1024d * 1024d)).ToString("0.##", CultureInfo.InvariantCulture)} {unitGb}";
        }
        return $"{(bytes / (1024d * 1024d * 1024d * 1024d)).ToString("0.##", CultureInfo.InvariantCulture)} {unitTb}";
    }

    public static int? ResolveAutoUpdateIntervalMinutes(SubHeaderMetadata? meta)
        => meta?.UpdateIntervalHours is int hours and > 0
            ? hours * 60
            : null;

    public static bool ShouldApplyHeaderAutoUpdateInterval(SubItem item, int headerMinutes)
        => headerMinutes > 0
            && !item.AutoUpdateIntervalUserSet
            && item.AutoUpdateInterval != headerMinutes;

    public static bool ShouldApplyHeaderProfileTitle(SubItem item, string? headerTitle)
        => !string.IsNullOrWhiteSpace(headerTitle)
            && !item.RemarksUserSet
            && !string.Equals(item.Remarks, headerTitle.Trim(), StringComparison.Ordinal);

    public static string FormatQuota(SubHeaderMetadata meta)
    {
        if (meta.TotalBytes <= 0)
        {
            return string.Empty;
        }

        var used = Math.Max(0, meta.UploadBytes) + Math.Max(0, meta.DownloadBytes);
        var usedGb = used / (1024d * 1024d * 1024d);
        var totalGb = meta.TotalBytes / (1024d * 1024d * 1024d);
        return $"{usedGb.ToString("0.#", CultureInfo.InvariantCulture)} / {totalGb.ToString("0.#", CultureInfo.InvariantCulture)} ГБ";
    }

    private static string DecodeMaybeBase64(string value)
    {
        const string prefix = "base64:";
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var payload = value[prefix.Length..].Trim();
        try
        {
            var bytes = Convert.FromBase64String(payload);
            return Encoding.UTF8.GetString(bytes).Trim();
        }
        catch (FormatException)
        {
            return value;
        }
    }

    private static void ParseUserInfo(string raw, SubHeaderMetadata meta)
    {
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1)
            {
                continue;
            }
            var k = part[..eq].Trim();
            var v = part[(eq + 1)..].Trim();
            if (!long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed < 0)
            {
                continue;
            }

            if (k.Equals("upload", StringComparison.OrdinalIgnoreCase)) { meta.UploadBytes = parsed; meta.HasUserInfo = true; }
            else if (k.Equals("download", StringComparison.OrdinalIgnoreCase)) { meta.DownloadBytes = parsed; meta.HasUserInfo = true; }
            else if (k.Equals("total", StringComparison.OrdinalIgnoreCase)) { meta.TotalBytes = parsed; meta.HasUserInfo = true; }
            else if (k.Equals("expire", StringComparison.OrdinalIgnoreCase)) meta.ExpireUnixSeconds = parsed;
        }
    }
}
