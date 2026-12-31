#nullable enable
using System.Text.RegularExpressions;

namespace ServiceLib.V2Flux;

/// <summary>Masks recognizable credential and network identifiers before application logs reach disk.</summary>
public static class LogRedactor
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(150);
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Assignments = new(
        @"(?<![\w-])(?<key>[""']?(?:authorization|proxy[_-]?authorization|password|passwd|pass|secret|token|key|api[_-]?key|public[_-]?key|private[_-]?key|pre[_-]?shared[_-]?key|short[_-]?ids?|sid|pbk|serverName|uuid|id|auth|cookie|user(?:name)?|subscription[_-]?url|address|server|endpoint|sni|host)[""']?[^\S\r\n]*[:=][^\S\r\n]*)(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|[^\r\n]*)", Options, MatchTimeout);
    private static readonly Regex CliSecretFlag = new(
        @"(?<flag>(?:^|\s)--(?:password|passwd|pass|secret|token|api[_-]?key)\s+)(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|\S+)", Options, MatchTimeout);
    private static readonly Regex Url = new(@"\b[a-z][a-z0-9+.-]*://[^\s#]*(?:#[^\r\n]*)?", Options, MatchTimeout);
    private static readonly Regex Auth = new(@"\b(?:Bearer|Basic)\s+[a-z0-9._~+/=-]+", Options, MatchTimeout);
    private static readonly Regex Uuid = new(@"\b(?:[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}|[0-9a-f]{32})\b", Options, MatchTimeout);
    private static readonly Regex Opaque = new(@"(?<![A-Za-z0-9+/_=-])(?=[A-Za-z0-9+/_=-]{24,})(?=[A-Za-z0-9+/_-]*[0-9+/_=-])[A-Za-z0-9+/_-]{24,}={0,2}(?![A-Za-z0-9+/_=-])", Options, MatchTimeout);
    private static readonly Regex Jwt = new(@"\beyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\b", Options, MatchTimeout);
    private static readonly Regex Email = new(@"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", Options, MatchTimeout);
    private static readonly Regex MacAddress = new(@"\b(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}\b", Options, MatchTimeout);
    private static readonly Regex Ip = new(@"(?<![\w.:%-])(?:\[[0-9a-f:.]+(?:%[0-9a-z_.~-]+)?\](?::[0-9]+)?|[0-9a-f:.]+(?:%[0-9a-z_.~-]+)?)(?![\w.:%-])", Options, MatchTimeout);
    private static readonly Regex HostPort = new(@"(?<![\w.-])(?=[a-z0-9.-]*[a-z])[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?:[0-9]+(?![\w:])", Options, MatchTimeout);
    private static readonly Regex Domain = new(@"(?<![\w.-])(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})(?![\w.-])", Options, MatchTimeout);
    private static readonly Regex UserPath = new(@"(?i)(?:[a-z]:[\\/](?:Users)[\\/][^\\/\r\n]+|/(?:home|Users)/[^\\/\r\n]+|/root(?:/[^\s""'<>|\r\n]+)?)", Options, MatchTimeout);
    private static readonly Regex Configuration = new(@"(?:\b(?:outbounds|inbounds|proxies|proxy-groups)\b)[\\""']*\s*:", Options, MatchTimeout);
    private static readonly HashSet<string> LogFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".json", ".yaml", ".yml", ".txt", ".log", ".db", ".cs", ".config" };

    public static string Redact(string? text, bool preserveTypeNames = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        try
        {
            if (text.Contains('\n') || text.Contains('\r'))
            {
                var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    lines[i] = RedactLine(lines[i], preserveTypeNames);
                }
                return string.Join('\n', lines);
            }
            return RedactLine(text, preserveTypeNames);
        }
        catch (RegexMatchTimeoutException)
        {
            return "<log entry redacted>";
        }
    }

    private static string RedactLine(string line, bool preserveTypeNames)
    {
        if (line.Length == 0)
        {
            return string.Empty;
        }
        // Never retain an arbitrary raw configuration line supplied by a core or exception.
        if (Configuration.IsMatch(line))
        {
            return "<configuration redacted>";
        }
        var value = Url.Replace(line, "<url>");
        value = UserPath.Replace(value, "<user-path>");
        value = CliSecretFlag.Replace(value, "${flag}<redacted>");
        value = Assignments.Replace(value, "${key}<redacted>");
        value = Auth.Replace(value, "<authorization>");
        value = Uuid.Replace(value, "<uuid>");
        value = Jwt.Replace(value, "<token>");
        value = Opaque.Replace(value, "<key>");
        value = Email.Replace(value, "<email>");
        value = MacAddress.Replace(value, "<mac>");
        value = Ip.Replace(value, match => IsAddress(match.Value) ? "<ip>" : match.Value);
        value = HostPort.Replace(value, "<endpoint>");
        return preserveTypeNames ? value : Domain.Replace(value, match =>
            LogFileExtensions.Contains(Path.GetExtension(match.Value)) ? match.Value : "<domain>");
    }

    private static bool IsAddress(string token)
    {
        if (token.StartsWith('[') && token.IndexOf(']') is > 0 and var close)
        {
            var inner = token[1..close];
            var innerZone = inner.IndexOf('%');
            return IPAddress.TryParse(innerZone < 0 ? inner : inner[..innerZone], out var bracketedIpv6)
                && bracketedIpv6.AddressFamily == AddressFamily.InterNetworkV6;
        }
        if (!token.Contains('.') && !token.Contains(':'))
        {
            return false;
        }
        if (token.Contains(':'))
        {
            var separator = token.LastIndexOf(':');
            if (separator > 0 && separator < token.Length - 1 && token[(separator + 1)..].All(char.IsAsciiDigit))
            {
                var host = token[..separator];
                if (host.Count(ch => ch == '.') == 3 && IPAddress.TryParse(host, out var ipv4Port)
                    && ipv4Port.AddressFamily == AddressFamily.InterNetwork)
                {
                    return true;
                }
            }
            var zone = token.IndexOf('%');
            return IPAddress.TryParse(zone < 0 ? token : token[..zone], out var ipv6)
                && ipv6.AddressFamily == AddressFamily.InterNetworkV6;
        }
        // IPAddress.TryParse accepts shorter dotted forms (e.g. "0.1.4", "8.0.6") as IPv4.
        return token.Count(ch => ch == '.') == 3 && IPAddress.TryParse(token, out var ipv4)
            && ipv4.AddressFamily == AddressFamily.InterNetwork;
    }
}
