using ServiceLib.Common;
using ServiceLib.V2Flux;

namespace V2Flux.Guard;

/// <summary>
/// Coordinates the singleton runtime guard services shared by V2FluxHostImpl
/// and the Desktop UI (without changing upstream ServiceLib interfaces).
/// </summary>
public static class GuardRuntimeServices
{
    private static readonly object InitLock = new();
    private static bool _initialized;
    private static Func<Task>? _reloadHandler;

    public static GuardRegistry Registry => GuardRegistry.Default;
    public static GuardHitLog HitLog => GuardHitLog.Default;
    public static GuardManifestService? Manifest { get; private set; }
    public static ProcessSignatureGuardService? SignatureGuard { get; private set; }

    public static void EnsureInitialized(bool signatureGuardEnabled, Func<Task>? onNewDetectionAsync = null)
    {
        lock (InitLock)
        {
            if (_initialized)
            {
                SignatureGuard?.SetEnabled(signatureGuardEnabled);
                return;
            }
            _initialized = true;
            _reloadHandler = onNewDetectionAsync;

            var cachePath = Utils.GetConfigPath(V2FluxConstants.GuardManifestCacheFileName);
            Manifest = new GuardManifestService(Registry, cachePath, V2FluxConstants.GuardManifestUrl);
            Manifest.LoadCached();
            Registry.Register(Manifest);

            SignatureGuard = new ProcessSignatureGuardService(Registry, HitLog, onNewDetectionAsync: onNewDetectionAsync);
            SignatureGuard.SetEnabled(signatureGuardEnabled);
            Registry.Register(SignatureGuard);
            SignatureGuard.StartBackgroundScan();

            // Best-effort background manifest refresh (only when signing keys are configured).
            if (Manifest.IsVerifierConfigured)
            {
                _ = Task.Run(async () =>
                {
                    try { await Manifest.RefreshAsync().ConfigureAwait(false); }
                    catch { /* Safe fallback to built-in / cache */ }
                });
            }
        }
    }

    public static Task RequestReloadAsync()
    {
        Func<Task>? handler;
        lock (InitLock) handler = _reloadHandler;
        return handler is null ? Task.CompletedTask : handler();
    }

    public static void Shutdown()
    {
        lock (InitLock)
        {
            SignatureGuard?.Dispose();
        }
    }
}
