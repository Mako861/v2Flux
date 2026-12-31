#nullable enable
namespace ServiceLib.V2Flux;

public sealed record SubscriptionExpiryNotice(
    string Bucket,
    string Title,
    string Message,
    string? Announce,
    string? WebPageUrl,
    string? SupportUrl);

/// <summary>
/// Non-spam expiry reminder evaluation across the approved thresholds:
/// 3d, 2d, 24h, 12h, 6h, 3h, and expired.
/// </summary>
public static class SubscriptionExpiryReminder
{
    public static SubscriptionExpiryNotice? Evaluate(
        long expireUnixSeconds,
        DateTimeOffset now,
        string? lastShownBucket,
        string? subName = null,
        string? announce = null,
        string? webPageUrl = null,
        string? supportUrl = null)
    {
        if (expireUnixSeconds <= 0)
        {
            return null;
        }

        DateTimeOffset expireAt;
        try
        {
            expireAt = DateTimeOffset.FromUnixTimeSeconds(expireUnixSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        var remaining = expireAt - now;
        var (bucket, title, message) = remaining switch
        {
            _ when remaining <= TimeSpan.Zero => (
                "expired",
                "Подписка истекла",
                FormatMessage(subName, "Срок действия подписки закончился. Продлите её, чтобы продолжить работу VPN.")),
            _ when remaining <= TimeSpan.FromHours(3) => (
                "3h",
                "До окончания подписки менее 3 часов",
                FormatMessage(subName, "Подписка скоро закончится (менее 3 ч). Продлите её заранее, чтобы избежать разрыва.")),
            _ when remaining <= TimeSpan.FromHours(6) => (
                "6h",
                "До окончания подписки менее 6 часов",
                FormatMessage(subName, "Подписка скоро закончится (менее 6 ч).")),
            _ when remaining <= TimeSpan.FromHours(12) => (
                "12h",
                "До окончания подписки менее 12 часов",
                FormatMessage(subName, "Подписка закончится менее чем через 12 ч.")),
            _ when remaining <= TimeSpan.FromHours(24) => (
                "24h",
                "До окончания подписки менее 24 часов",
                FormatMessage(subName, "Подписка закончится менее чем через сутки.")),
            _ when remaining <= TimeSpan.FromDays(2) => (
                "2d",
                "До окончания подписки менее 2 дней",
                FormatMessage(subName, "Подписка закончится менее чем через 2 дня.")),
            _ when remaining <= TimeSpan.FromDays(3) => (
                "3d",
                "До окончания подписки менее 3 дней",
                FormatMessage(subName, "Подписка закончится менее чем через 3 дня.")),
            _ => (string.Empty, string.Empty, string.Empty)
        };

        if (bucket.Length == 0)
        {
            return null;
        }

        if (string.Equals(lastShownBucket, bucket, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new SubscriptionExpiryNotice(
            bucket,
            title,
            message,
            string.IsNullOrWhiteSpace(announce) ? null : announce.Trim(),
            string.IsNullOrWhiteSpace(webPageUrl) ? null : webPageUrl.Trim(),
            string.IsNullOrWhiteSpace(supportUrl) ? null : supportUrl.Trim());
    }

    private static string FormatMessage(string? subName, string body)
        => string.IsNullOrWhiteSpace(subName) ? body : $"{subName}: {body}";
}
