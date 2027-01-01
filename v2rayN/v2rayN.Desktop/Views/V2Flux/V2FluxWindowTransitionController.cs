#nullable enable
namespace v2rayN.Desktop.Views;

internal sealed class V2FluxWindowTransitionController(
    Window window, Control windowChromeBorder, Control mainSectionHost, Action<bool> applyMode)
{
    private CancellationTokenSource? _minimalTransitionCts;

    internal void Reset()
    {
        _minimalTransitionCts?.Cancel();
        _minimalTransitionCts = null;
        RestoreLayeredWindow(window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        windowChromeBorder.RenderTransform = null;
        windowChromeBorder.Opacity = 1;
        mainSectionHost.Opacity = 1;
    }

    private bool _minimalAddedLayered;
    private IntPtr _minimalOriginalExStyle;
    private const double MinimalFadeOutMs = 130.0;
    private const double MinimalFadeInMs = 210.0;
    private const int GwlExStyle = -20;
    private static readonly IntPtr WsExLayered = new(0x00080000);
    private const uint LwaAlpha = 0x00000002;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);

    private static IntPtr GetWindowLongCompat(IntPtr hWnd, int nIndex)
        => IntPtr.Size == 8 ? GetWindowLongPtrW(hWnd, nIndex) : new IntPtr(GetWindowLongW(hWnd, nIndex));

    private static IntPtr SetWindowLongCompat(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        => IntPtr.Size == 8 ? SetWindowLongPtrW(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLongW(hWnd, nIndex, dwNewLong.ToInt32()));

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    internal static double EaseInOutSine(double t)
    {
        var c = Math.Clamp(t, 0.0, 1.0);
        return -(Math.Cos(Math.PI * c) - 1.0) / 2.0;
    }

    internal static byte ComputeDissolveAlpha(double progress, bool fadeIn)
    {
        var eased = EaseInOutSine(progress);
        var factor = fadeIn ? eased : 1.0 - eased;
        return (byte)Math.Clamp((int)Math.Round(factor * 255.0), 0, 255);
    }

    private async Task WaitAnimationFrameAsync(CancellationToken token)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = token.Register(() => tcs.TrySetCanceled(token));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        using var timeoutReg = timeout.Token.Register(() => tcs.TrySetResult());
        window.RequestAnimationFrame(_ => tcs.TrySetResult());
        await tcs.Task;
    }

    private void EnsureLayeredWindow(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }
        var exStyle = GetWindowLongCompat(hwnd, GwlExStyle);
        if (!_minimalAddedLayered && (exStyle.ToInt64() & WsExLayered.ToInt64()) == 0)
        {
            _minimalOriginalExStyle = exStyle;
            _minimalAddedLayered = true;
            SetWindowLongCompat(hwnd, GwlExStyle, new IntPtr(exStyle.ToInt64() | WsExLayered.ToInt64()));
        }
        SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
    }

    private void RestoreLayeredWindow(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }
        SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
        if (_minimalAddedLayered)
        {
            _minimalAddedLayered = false;
            SetWindowLongCompat(hwnd, GwlExStyle, _minimalOriginalExStyle);
        }
    }

    internal async Task TransitionAsync(bool minimal, Action applyHomeLayout)
    {
        _minimalTransitionCts?.Cancel();
        _minimalTransitionCts = null;

        var hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        var canAnimate = OperatingSystem.IsWindows()
            && window.IsVisible
            && window.IsLoaded
            && hwnd != IntPtr.Zero
            && window.WindowState != WindowState.Minimized;

        if (!canAnimate)
        {
            applyHomeLayout();
            Reset();
            applyMode(minimal);
            return;
        }

        var cts = new CancellationTokenSource();
        _minimalTransitionCts = cts;
        var token = cts.Token;

        try
        {
            EnsureLayeredWindow(hwnd);
            windowChromeBorder.RenderTransformOrigin = RelativePoint.Center;
            var outScale = new Avalonia.Media.ScaleTransform(1.0, 1.0);
            var endOutScale = minimal ? 0.96 : 1.025;
            windowChromeBorder.RenderTransform = outScale;

            // Phase 1: Smooth VSync-locked fade-out + directional scale-out (no resize/relayout -> zero DWM stretching).
            var fadeOutWatch = System.Diagnostics.Stopwatch.StartNew();
            while (!token.IsCancellationRequested && window.IsVisible)
            {
                var progress = Math.Clamp(fadeOutWatch.Elapsed.TotalMilliseconds / MinimalFadeOutMs, 0.0, 1.0);
                var eased = EaseInOutSine(progress);
                var curScale = 1.0 + ((endOutScale - 1.0) * eased);
                outScale.ScaleX = curScale;
                outScale.ScaleY = curScale;
                windowChromeBorder.Opacity = 1.0 - eased;
                SetLayeredWindowAttributes(hwnd, 0, ComputeDissolveAlpha(progress, fadeIn: false), LwaAlpha);
                if (progress >= 1.0)
                {
                    break;
                }
                await WaitAnimationFrameAsync(token);
            }

            if (token.IsCancellationRequested || !ReferenceEquals(_minimalTransitionCts, cts))
            {
                return;
            }
            if (!window.IsVisible || window.WindowState == WindowState.Minimized)
            {
                applyHomeLayout();
                Reset();
                applyMode(minimal);
                return;
            }

            // Phase 2: Atomic swap while invisible (alpha = 0, Opacity = 0).
            SetLayeredWindowAttributes(hwnd, 0, 0, LwaAlpha);
            windowChromeBorder.Opacity = 0.0;
            applyHomeLayout();
            applyMode(minimal);

            // Wait two VSync frames so Avalonia and DXGI finish presenting the crisp final window size.
            await WaitAnimationFrameAsync(token);
            await WaitAnimationFrameAsync(token);

            if (token.IsCancellationRequested || !ReferenceEquals(_minimalTransitionCts, cts))
            {
                return;
            }
            if (!window.IsVisible || window.WindowState == WindowState.Minimized)
            {
                Reset();
                return;
            }

            // Phase 3: Smooth VSync-locked fade-in + subtle directional scale settle.
            var startInScale = minimal ? 1.04 : 0.955;
            var inScale = new Avalonia.Media.ScaleTransform(startInScale, startInScale);
            windowChromeBorder.RenderTransform = inScale;

            var fadeInWatch = System.Diagnostics.Stopwatch.StartNew();
            while (!token.IsCancellationRequested && window.IsVisible)
            {
                var progress = Math.Clamp(fadeInWatch.Elapsed.TotalMilliseconds / MinimalFadeInMs, 0.0, 1.0);
                var eased = EaseInOutSine(progress);
                var curScale = startInScale + ((1.0 - startInScale) * eased);
                inScale.ScaleX = curScale;
                inScale.ScaleY = curScale;
                windowChromeBorder.Opacity = eased;
                SetLayeredWindowAttributes(hwnd, 0, ComputeDissolveAlpha(progress, fadeIn: true), LwaAlpha);
                if (progress >= 1.0)
                {
                    break;
                }
                await WaitAnimationFrameAsync(token);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer transition superseded this one.
        }
        finally
        {
            if (ReferenceEquals(_minimalTransitionCts, cts))
            {
                _minimalTransitionCts = null;
                windowChromeBorder.RenderTransform = null;
                windowChromeBorder.Opacity = 1.0;
                mainSectionHost.Opacity = 1.0;
                RestoreLayeredWindow(hwnd);
            }
            cts.Dispose();
        }
    }
}
