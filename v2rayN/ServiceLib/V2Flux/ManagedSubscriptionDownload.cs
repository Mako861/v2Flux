#nullable enable
using ServiceLib.Handler.Fmt;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ServiceLib.Tests")]

namespace ServiceLib.V2Flux;

/// <summary>Downloads each managed document using the selected subscription mode.</summary>
internal static class ManagedSubscriptionDownload
{
    internal readonly record struct Result(string Content, bool RequiresAdaptation);

    internal static string UserAgent(SubItem item) => ManagedProfilePolicy.IsManagedSubscription(item)
        ? V2FluxConstants.UserAgentV2Flux
        : item.UserAgent.IsNullOrEmpty() ? V2FluxConstants.UserAgentV2RayN : item.UserAgent;

    internal static DownloadService CreateClient(SubItem item, bool useProxy)
    {
        if (!HttpRequestHeadersHelper.TryParse(item.RequestHeaders, out var headers))
        {
            throw new FormatException(ResUI.SubRequestHeadersInvalid);
        }

        if (ManagedProfilePolicy.IsManagedSubscription(item)) headers.Remove("User-Agent");
        var handler = HttpClientHelper.Instance.CreateFallbackHandler(useProxy, new());
        return new DownloadService
        {
            Handler = HttpRequestHeadersHelper.CreateHandler(handler, UserAgent(item), "*/*", headers),
            DisposeHandler = true
        };
    }

    // Managed feeds are independent JSON documents. Never import a partial refresh.
    internal static async Task<Result> DownloadAllAsync(SubItem item,
        Func<string, CancellationToken, Task<string>> download, CancellationToken token)
    {
        var extra = item.MoreUrl.TrimEx().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var combined = extra.Length == 0 ? null : new JsonArray();
        var adapt = false;
        foreach (var url in extra.Prepend(item.Url.TrimEx()))
        {
            token.ThrowIfCancellationRequested();
            var content = await download(Utils.GetPunycode(url), token);
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(content))
            {
                return new(string.Empty, false);
            }
            var configs = V2rayFmt.ParseManagedSubscription(content);
            if (configs.Count == 0)
            {
                return new(string.Empty, false);
            }
            adapt |= !configs.All(HasForkRules);
            if (combined is null)
            {
                return new(content, adapt);
            }
            foreach (var config in configs) combined.Add(config.DeepClone());
        }
        return new(combined!.ToJsonString(), adapt);
    }

    internal static void NotifyAdaptation(bool requiresAdaptation, bool imported, Action<string> notify)
    {
        if (requiresAdaptation && imported)
            notify("Получена конфигурация Xray без правил v2Flux. Она будет адаптирована для v2Flux при запуске профиля.");
    }

    private static bool HasForkRules(JsonObject config)
    {
        if ((config["routing"] as JsonObject)?["rules"] is not JsonArray rules)
        {
            return false;
        }
        foreach (var node in rules)
        {
            if (node is not JsonObject rule)
            {
                continue;
            }
            if (rule["ruleTag"] is JsonValue tag && tag.TryGetValue<string>(out var text) &&
                (text.Contains(V2FluxConstants.UserRulesMarker, StringComparison.OrdinalIgnoreCase)
                 || text.Contains("USER_UP_RULES", StringComparison.OrdinalIgnoreCase)
                 || text.Contains("USER_DOWN_RULES", StringComparison.OrdinalIgnoreCase))) return true;
            var process = rule["process"];
            IEnumerable<JsonNode?> values = process is JsonArray array ? array : new[] { process };
            if (values.Any(value => value is JsonValue v && v.TryGetValue<string>(out var matcher) &&
                (matcher.StartsWith("regexp:", StringComparison.OrdinalIgnoreCase) ||
                 matcher.StartsWith("path-regexp:", StringComparison.OrdinalIgnoreCase)))) return true;
        }
        return false;
    }
}
