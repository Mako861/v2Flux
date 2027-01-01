#nullable enable
using Avalonia.Controls;
using ServiceLib.V2Flux;
using V2Flux.Guard;
using v2rayN.Desktop.Common;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxServiceSettingsWindow : Window
{
    private bool _initializing;
    private bool _closed;

    public V2FluxServiceSettingsWindow()
    {
        InitializeComponent();
        V2FluxWindowChrome.Apply(this);
        Closed += (_, _) => _closed = true;
        _initializing = true;
        var enabled = ConfigTextHandler.Config.V2FluxItem?.SignatureGuardEnabled ?? true;
        tglSignatureGuard.IsChecked = enabled;
        _initializing = false;

        RefreshStatus();

        tglSignatureGuard.IsCheckedChanged += (_, _) =>
        {
            if (_initializing) return;
            var isEnabled = tglSignatureGuard.IsChecked == true;
            var previous = !isEnabled;
            GuardRuntimeServices.SignatureGuard?.SetEnabled(isEnabled);
            V2FluxUiAction.Dispatch(async () =>
            {
                try
                {
                    await ConfigTextHandler.SaveSettingsAsync(cfg =>
                    {
                        cfg.V2FluxItem ??= new();
                        cfg.V2FluxItem.SignatureGuardEnabled = isEnabled;
                    });
                    await GuardRuntimeServices.RequestReloadAsync();
                }
                catch
                {
                    GuardRuntimeServices.SignatureGuard?.SetEnabled(previous);
                    if (!_closed)
                    {
                        _initializing = true;
                        try { tglSignatureGuard.IsChecked = previous; }
                        finally { _initializing = false; }
                    }
                    throw;
                }
                if (!_closed)
                {
                    RefreshStatus();
                }
            });
        };

        btnUpdateManifest.Click += (_, _) => V2FluxUiAction.Dispatch(RefreshManifestAsync);
        btnClearCache.Click += (_, _) =>
        {
            GuardRuntimeServices.SignatureGuard?.ClearCache();
            RefreshStatus();
        };
        btnClearHitLog.Click += (_, _) => GuardHitLog.Default.Clear();
        btnClose.Click += (_, _) => Close();
    }

    private void RefreshStatus()
    {
        var manifest = GuardRuntimeServices.Manifest?.GetStatus();
        txtManifestStatus.Text = manifest is null
            ? Loc.Format("V2F_ServiceManifestStatus", BuiltInGuardRuleProvider.BuiltInVersion, GuardRegistry.Default.GetSnapshot().Rules.Count, "builtin")
            : Loc.Format("V2F_ServiceManifestStatus", manifest.Version, manifest.RuleCount, manifest.Source);

        var cacheCount = GuardRuntimeServices.SignatureGuard?.CacheCount ?? 0;
        var detectedCount = GuardRuntimeServices.SignatureGuard?.DetectedPathsCount ?? 0;
        txtCacheStatus.Text = Loc.Format("V2F_ServiceCacheStatus", cacheCount, detectedCount);

        if (GuardRuntimeServices.Manifest is not null && !GuardRuntimeServices.Manifest.IsVerifierConfigured)
        {
            btnUpdateManifest.IsEnabled = false;
        }
    }

    private async Task RefreshManifestAsync()
    {
        btnUpdateManifest.IsEnabled = false;
        txtManifestResult.IsVisible = false;
        try
        {
            if (GuardRuntimeServices.Manifest is null)
            {
                txtManifestResult.Text = Loc.Format("V2F_ServiceManifestFailed", "manifest service is not initialized");
                txtManifestResult.IsVisible = true;
                return;
            }
            var ok = await GuardRuntimeServices.Manifest.RefreshAsync();
            if (ok)
            {
                await GuardRuntimeServices.RequestReloadAsync();
            }
            if (_closed) return;
            var status = GuardRuntimeServices.Manifest.GetStatus();
            txtManifestResult.Text = ok
                ? Loc.Get("V2F_ServiceManifestUpdated")
                : Loc.Format("V2F_ServiceManifestFailed", status.LastError ?? "unknown");
            txtManifestResult.IsVisible = true;
            RefreshStatus();
        }
        finally
        {
            if (!_closed)
            {
                btnUpdateManifest.IsEnabled = GuardRuntimeServices.Manifest?.IsVerifierConfigured ?? true;
            }
        }
    }
}
