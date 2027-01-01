using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Security;
using V2Flux.Core;

namespace V2Flux.Guard;

public sealed record SignedGuardManifestEnvelope(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("payloadBase64")] string PayloadBase64,
    [property: JsonPropertyName("signatureBase64")] string SignatureBase64,
    [property: JsonPropertyName("keyId")] string? KeyId = null);

public sealed record GuardManifestPayload(
    [property: JsonPropertyName("rules")] List<GuardManifestRuleDto>? Rules = null,
    [property: JsonPropertyName("dnsPolicies")] List<GuardManifestDnsPolicyDto>? DnsPolicies = null,
    [property: JsonPropertyName("publishers")] List<GuardManifestPublisherDto>? Publishers = null,
    [property: JsonPropertyName("disabledRuleIds")] List<string>? DisabledRuleIds = null,
    [property: JsonPropertyName("version")] string? Version = null,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset? UpdatedAt = null);

public sealed record GuardManifestRuleDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("pattern")] string Pattern,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("noResolve")] bool NoResolve = false);

public sealed record GuardManifestDnsPolicyDto(
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("target")] string Target);

public sealed record GuardManifestPublisherDto(
    [property: JsonPropertyName("publisherPattern")] string PublisherPattern,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("category")] string Category);

public interface IManifestSignatureVerifier
{
    bool IsConfigured => true;
    bool Verify(ReadOnlySpan<byte> payloadBytes, ReadOnlySpan<byte> signatureBytes, string? keyId = null);
}

/// <summary>
/// Verifies ECDSA P-256 / SHA-256 signatures using built-in .NET cryptography
/// (no extra NuGet packages required). Supports multiple pinned keys by keyId
/// for key rotation. When no public keys are pinned, returns false so the client
/// safely stays on the built-in baseline ruleset.
/// </summary>
public sealed class EcdsaManifestSignatureVerifier : IManifestSignatureVerifier
{
    public const string DefaultKeyId = "primary";

    // Populate with Base64-encoded SubjectPublicKeyInfo (SPKI) of the release signing key(s).
    public static readonly IReadOnlyDictionary<string, string> DefaultPublicKeysSpkiBase64 =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.OrdinalIgnoreCase);

    public EcdsaManifestSignatureVerifier(string? publicKeySpkiBase64 = null)
        : this(BuildSingleKeyMap(publicKeySpkiBase64))
    {
    }

    public EcdsaManifestSignatureVerifier(IReadOnlyDictionary<string, string> publicKeysSpkiBase64)
    {
        foreach (var (id, base64) in publicKeysSpkiBase64)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(base64))
            {
                continue;
            }
            try
            {
                _keys[id] = Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
                // Ignore malformed key entries safely.
            }
        }
    }

    public bool IsConfigured => _keys.Count > 0;

    public bool Verify(ReadOnlySpan<byte> payloadBytes, ReadOnlySpan<byte> signatureBytes, string? keyId = null)
    {
        if (_keys.Count == 0 || signatureBytes.IsEmpty)
        {
            return false;
        }
        var effectiveKeyId = string.IsNullOrWhiteSpace(keyId) ? DefaultKeyId : keyId;
        if (!_keys.TryGetValue(effectiveKeyId, out var spkiBytes) || spkiBytes.Length == 0)
        {
            return false;
        }
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spkiBytes, out _);
            return ecdsa.VerifyData(payloadBytes, signatureBytes, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static IReadOnlyDictionary<string, string> BuildSingleKeyMap(string? publicKeySpkiBase64)
    {
        if (string.IsNullOrWhiteSpace(publicKeySpkiBase64))
        {
            return DefaultPublicKeysSpkiBase64;
        }
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [DefaultKeyId] = publicKeySpkiBase64
        };
    }
}

public sealed record GuardManifestStatus(
    string Version,
    int RuleCount,
    DateTimeOffset? UpdatedAtUtc,
    string Source,
    string? LastError);

/// <summary>
/// Loads and refreshes an ECDSA-signed delta manifest that extends the built-in
/// guard ruleset. Any network error or invalid signature fails safely back to
/// the last verified cache or the built-in baseline.
/// </summary>
public sealed class GuardManifestService : IGuardRuleProvider
{
    public const int MaxManifestBytes = 1024 * 1024;

    private readonly object _lock = new();
    private readonly GuardRegistry _registry;
    private readonly IManifestSignatureVerifier _verifier;
    private readonly string _cachePath;
    private readonly string _manifestUrl;
    private readonly Func<string, CancellationToken, Task<string>> _downloader;
    private GuardProviderContribution _contribution = GuardProviderContribution.Empty;
    private GuardManifestStatus _status = new(BuiltInGuardRuleProvider.BuiltInVersion, 0, null, "builtin", null);
    private bool _hasAppliedManifest;
    private string? _appliedVersion;
    private DateTimeOffset _appliedUpdatedAtUtc;

    public string Name => "signed-manifest";
    public int Priority => 200;
    public bool IsVerifierConfigured => _verifier.IsConfigured;

    public GuardManifestService(
        GuardRegistry registry,
        string cachePath,
        string manifestUrl,
        IManifestSignatureVerifier? verifier = null,
        Func<string, CancellationToken, Task<string>>? downloader = null)
    {
        _registry = registry;
        _cachePath = cachePath;
        _manifestUrl = manifestUrl;
        _verifier = verifier ?? new EcdsaManifestSignatureVerifier();
        _downloader = downloader ?? DefaultDownloadAsync;
    }

    public GuardProviderContribution GetContribution()
    {
        lock (_lock) return _contribution;
    }

    public GuardManifestStatus GetStatus()
    {
        lock (_lock) return _status;
    }

    public bool LoadCached()
    {
        if (!File.Exists(_cachePath))
        {
            return false;
        }
        try
        {
            var info = new FileInfo(_cachePath);
            if (info.Length > MaxManifestBytes)
            {
                SetError("Cached manifest exceeds maximum allowed size.");
                return false;
            }
            var json = File.ReadAllText(_cachePath, Encoding.UTF8);
            if (TryVerifyAndApply(json, "cache", out var error))
            {
                return true;
            }
            SetError(error ?? "Cached manifest signature verification failed.");
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SetError($"Failed to load cached manifest: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        if (!_verifier.IsConfigured)
        {
            SetError("Manifest signing keys are not configured.");
            return false;
        }
        try
        {
            var json = await _downloader(_manifestUrl, ct).ConfigureAwait(false);
            if (!TryVerifyAndApply(json, "remote", out var error))
            {
                SetError(error ?? "Invalid manifest signature or payload.");
                return false;
            }
            WriteCacheAtomic(json);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException)
        {
            SetError(ex.Message);
            return false;
        }
    }

    internal bool TryVerifyAndApply(string json, string source, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxManifestBytes)
        {
            error = "Manifest is empty or exceeds maximum allowed size.";
            return false;
        }
        SignedGuardManifestEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<SignedGuardManifestEnvelope>(json);
        }
        catch (JsonException ex)
        {
            error = $"Malformed manifest JSON: {ex.Message}";
            return false;
        }
        if (envelope is null || string.IsNullOrWhiteSpace(envelope.PayloadBase64) || string.IsNullOrWhiteSpace(envelope.SignatureBase64))
        {
            error = "Manifest envelope is missing payload or signature.";
            return false;
        }

        byte[] payloadBytes;
        byte[] signatureBytes;
        try
        {
            payloadBytes = Convert.FromBase64String(envelope.PayloadBase64);
            signatureBytes = Convert.FromBase64String(envelope.SignatureBase64);
        }
        catch (FormatException)
        {
            error = "Manifest payload or signature is not valid Base64.";
            return false;
        }

        if (payloadBytes.Length > MaxManifestBytes)
        {
            error = "Manifest payload exceeds maximum allowed size.";
            return false;
        }

        if (!_verifier.Verify(payloadBytes, signatureBytes, envelope.KeyId))
        {
            error = "Manifest signature verification failed.";
            return false;
        }

        GuardManifestPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<GuardManifestPayload>(payloadBytes);
        }
        catch (JsonException ex)
        {
            error = $"Malformed manifest payload: {ex.Message}";
            return false;
        }
        if (payload is null)
        {
            error = "Manifest payload is empty.";
            return false;
        }

        // Metadata MUST be covered by the signed payload so unsigned envelope fields cannot be spoofed.
        if (string.IsNullOrWhiteSpace(payload.Version) || !payload.UpdatedAt.HasValue)
        {
            error = "Signed manifest payload must include version and updatedAt.";
            return false;
        }
        var signedVersion = payload.Version.Trim();
        var signedUpdatedAtUtc = payload.UpdatedAt.Value.ToUniversalTime();
        if (!string.IsNullOrWhiteSpace(envelope.Version)
            && !string.Equals(envelope.Version.Trim(), signedVersion, StringComparison.Ordinal))
        {
            error = "Manifest envelope version does not match signed payload.";
            return false;
        }
        if (envelope.UpdatedAt != default
            && envelope.UpdatedAt.ToUniversalTime() != signedUpdatedAtUtc)
        {
            error = "Manifest envelope timestamp does not match signed payload.";
            return false;
        }

        var contribution = MapPayload(payload);
        lock (_lock)
        {
            if (_hasAppliedManifest)
            {
                if (signedUpdatedAtUtc < _appliedUpdatedAtUtc)
                {
                    error = "Manifest rollback rejected (older timestamp).";
                    return false;
                }
                if (Version.TryParse(signedVersion, out var incomingVer)
                    && Version.TryParse(_appliedVersion, out var appliedVer)
                    && incomingVer < appliedVer)
                {
                    error = "Manifest rollback rejected (older version).";
                    return false;
                }
            }
            _hasAppliedManifest = true;
            _appliedVersion = signedVersion;
            _appliedUpdatedAtUtc = signedUpdatedAtUtc;
            _contribution = contribution;
            _status = new GuardManifestStatus(signedVersion, contribution.Rules.Count, signedUpdatedAtUtc, source, null);
        }
        _registry.NotifyProviderUpdated(signedVersion, signedUpdatedAtUtc);
        return true;
    }

    private void SetError(string message)
    {
        lock (_lock)
        {
            _status = _status with { LastError = message };
        }
    }

    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();

    private static HttpClient CreateSharedHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(V2FluxConstants.UserAgentV2Flux);
        return client;
    }

    private void WriteCacheAtomic(string json)
    {
        var tmp = $"{_cachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            FileAclHelper.WriteAllBytesOwnerOnly(tmp, Encoding.UTF8.GetBytes(json));
            File.Move(tmp, _cachePath, overwrite: true);
            FileAclHelper.RestrictFileToCurrentUser(_cachePath);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static GuardProviderContribution MapPayload(GuardManifestPayload payload)
    {
        var rules = new List<GuardRuleEntry>();
        foreach (var r in payload.Rules ?? [])
        {
            if (string.IsNullOrWhiteSpace(r.Pattern)) continue;
            if (XrayRuleConverter.HasUnsafeLineCharacters(r.Pattern)) continue;
            if (!Enum.TryParse<GuardMatchKind>(r.Kind, ignoreCase: true, out var kind)) continue;
            if (r.Pattern.Contains(',')) continue;
            if (!Enum.TryParse<GuardAction>(r.Action, ignoreCase: true, out var action)) continue;
            rules.Add(new(r.Id, r.Category, kind, r.Pattern, action, r.Description, r.NoResolve));
        }

        var dns = new List<GuardDnsPolicyEntry>();
        foreach (var d in payload.DnsPolicies ?? [])
        {
            if (string.IsNullOrWhiteSpace(d.Match) || string.IsNullOrWhiteSpace(d.Target)) continue;
            if (XrayRuleConverter.HasUnsafeLineCharacters(d.Match) || XrayRuleConverter.HasUnsafeLineCharacters(d.Target)) continue;
            dns.Add(new(d.Match, d.Target));
        }

        var publishers = new List<GuardPublisherRule>();
        foreach (var p in payload.Publishers ?? [])
        {
            if (string.IsNullOrWhiteSpace(p.PublisherPattern)) continue;
            if (!Enum.TryParse<GuardAction>(p.Action, ignoreCase: true, out var action)) continue;
            publishers.Add(new(p.PublisherPattern, action, p.Category));
        }

        var disabledIds = (payload.DisabledRuleIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new GuardProviderContribution(rules, dns, publishers, disabledIds);
    }

    private static async Task<string> DefaultDownloadAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("Remote manifest URL must use https://.");
        }
        using var response = await SharedHttpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxManifestBytes)
        {
            throw new IOException("Remote manifest exceeds maximum allowed size.");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > MaxManifestBytes)
            {
                throw new IOException("Remote manifest exceeds maximum allowed size.");
            }
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
