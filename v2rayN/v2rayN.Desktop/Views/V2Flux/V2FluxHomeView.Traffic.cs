#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxHomeView
{
    private bool _savingTraffic;
    private V2FluxTrafficSampler? _trafficSampler;
    private ViewUpdateScope? _trafficSamplerScope;

    private bool IsRealTimeSpeedEnabled =>
        _config.GuiItem.DisplayRealTimeSpeed;

    private bool IsTrafficRenderingActive =>
        IsRealTimeSpeedEnabled && _config.V2FluxItem?.MinimalHomeMode != true && _config.V2FluxItem?.HideHomeTraffic != true && panelTrafficHost.IsVisible && cardTrafficExpanded.IsVisible;

    internal bool IsTrafficSamplerRunning =>
        _trafficSampler is not null;

    internal async Task SetTrafficHiddenAsync(bool hide)
    {
        if (_savingTraffic || _config.V2FluxItem.HideHomeTraffic == hide)
        {
            return;
        }

        _savingTraffic = true;
        btnHideTraffic.IsEnabled = btnShowTraffic.IsEnabled = false;
        try
        {
            if (await _home.SetTrafficHiddenAsync(hide) != 0)
            {
                _reportError(Loc.Get("V2F_WriteError"));
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(V2FluxHomeView), ex);
            _reportError(Loc.Get("V2F_WriteError"));
        }
        finally
        {
            ReloadTrafficVisibility();
            V2FluxUiAction.Dispatch(() => StatisticsManager.Instance.Reconfigure(_config));
            btnHideTraffic.IsEnabled = btnShowTraffic.IsEnabled = true;
            _savingTraffic = false;
        }
    }

    public void ReloadTrafficVisibility()
    {
        ApplyTrafficVisibility(_config.V2FluxItem?.HideHomeTraffic == true);
    }

    private void ApplyTrafficVisibility(bool hidden)
    {
        if (!IsRealTimeSpeedEnabled)
        {
            panelTrafficHost.IsVisible = false;
            StopTrafficSampler();
            ResetTrafficDisplay();
            return;
        }

        panelTrafficHost.IsVisible = true;
        cardTrafficExpanded.IsVisible = !hidden;
        cardTrafficCollapsed.IsVisible = hidden;
        SyncTrafficSampler(hidden);
        if (hidden)
        {
            ClearTrafficPoints();
        }
    }

    internal void SetWindowVisible(bool visible)
    {
        if (_windowVisible == visible)
        {
            return;
        }
        _windowVisible = visible;
        if (visible)
        {
            UpdateConnectionTimer();
            _durationTimer?.Start();
            SyncTrafficSampler(_config.V2FluxItem?.HideHomeTraffic == true);
        }
        else
        {
            _durationTimer?.Stop();
            StopTrafficSampler();
        }
    }

    private void SyncTrafficSampler(bool hidden)
    {
        var shouldRun = _windowVisible && _trafficSamplerScope is not null && IsRealTimeSpeedEnabled && !hidden && _config.V2FluxItem?.MinimalHomeMode != true;
        if (shouldRun)
        {
            if (_trafficSampler is null && _trafficSamplerScope is { } scope)
            {
                _trafficSampler = new V2FluxTrafficSampler((down, up, active) =>
                    scope.Post(() => UpdateTraffic(down, up, active)));
                _trafficSampler.Start();
            }
            return;
        }

        StopTrafficSampler();
        if (!IsRealTimeSpeedEnabled)
        {
            ResetTrafficDisplay();
        }
    }

    private void StopTrafficSampler()
    {
        if (_trafficSampler is not null)
        {
            _trafficSampler.Dispose();
            _trafficSampler = null;
        }
        _home.MihomoTrafficActive = false;
    }

    private void ClearTrafficPoints()
    {
        _trafficHistory.Clear();
        polyTrafficDown.Points = new List<Avalonia.Point>();
        polyTrafficUp.Points = new List<Avalonia.Point>();
        txtTrafficPeak.Text = Loc.Get("V2F_S078");
    }

    private void ResetTrafficDisplay()
    {
        txtSpeedProxy.Text = "–";
        txtSpeedDirect.Text = "–";
        ClearTrafficPoints();
    }

    private void UpdateTraffic(long down, long up, bool active)
    {
        if (!IsTrafficRenderingActive)
        {
            _home.MihomoTrafficActive = false;
            if (!IsRealTimeSpeedEnabled)
            {
                ResetTrafficDisplay();
            }
            return;
        }

        _home.MihomoTrafficActive = active;
        if (active)
        {
            lblSpeedPrimary.Text = Loc.Get("V2F_S076");
            lblSpeedSecondary.Text = Loc.Get("V2F_S077");
            AddTrafficSample(down, up);
            return;
        }

        var status = StatusBarViewModel.Instance;
        lblSpeedPrimary.Text = "PROXY";
        lblSpeedSecondary.Text = "DIRECT";
        txtSpeedProxy.Text = string.IsNullOrWhiteSpace(status.SpeedProxyDisplay) ? "–" : status.SpeedProxyDisplay;
        txtSpeedDirect.Text = string.IsNullOrWhiteSpace(status.SpeedDirectDisplay) ? "–" : status.SpeedDirectDisplay;
        _trafficHistory.Clear();
        RenderTrafficChart();
    }

    internal void AddTrafficSample(long down, long up)
    {
        _trafficHistory.Enqueue((down, up));
        while (_trafficHistory.Count > TrafficHistoryCapacity)
        {
            _trafficHistory.Dequeue();
        }
        txtSpeedProxy.Text = V2FluxTrafficSampler.FormatSpeed(down);
        txtSpeedDirect.Text = V2FluxTrafficSampler.FormatSpeed(up);
        RenderTrafficChart();
    }

    internal void ApplyResponsiveLayout(double width)
    {
        if (width <= 0 || _config.V2FluxItem?.MinimalHomeMode == true)
        {
            return;
        }

        var mode = width >= 1120 ? 0 : (width >= 960 ? 1 : 2);
        if (mode == _responsiveMode)
        {
            return;
        }
        _responsiveMode = mode;

        if (mode == 0) // Wide (>= 1120)
        {
            homeRootGrid.ColumnDefinitions = ColumnDefinitions.Parse("340,*,310");
            homeRootGrid.RowDefinitions = RowDefinitions.Parse("*");
            homeRootGrid.ColumnSpacing = 14;
            homeRootGrid.RowSpacing = 0;

            Grid.SetRow(colServers, 0);
            Grid.SetColumn(colServers, 0);
            Grid.SetRowSpan(colServers, 1);

            Grid.SetRow(colHero, 0);
            Grid.SetColumn(colHero, 1);

            Grid.SetRow(colRight, 0);
            Grid.SetColumn(colRight, 2);
            colRight.ColumnDefinitions = ColumnDefinitions.Parse("*");
            colRight.RowDefinitions = RowDefinitions.Parse("*,Auto");
            colRight.ColumnSpacing = 0;
            colRight.RowSpacing = 14;
            colRight.MaxHeight = double.PositiveInfinity;

            Grid.SetRow(cardSubscription, 0);
            Grid.SetColumn(cardSubscription, 0);
            Grid.SetRow(panelTrafficHost, 1);
            Grid.SetColumn(panelTrafficHost, 0);
        }
        else if (mode == 1) // Compact (960..1119)
        {
            homeRootGrid.ColumnDefinitions = ColumnDefinitions.Parse("268,*,258");
            homeRootGrid.RowDefinitions = RowDefinitions.Parse("*");
            homeRootGrid.ColumnSpacing = 10;
            homeRootGrid.RowSpacing = 0;

            Grid.SetRow(colServers, 0);
            Grid.SetColumn(colServers, 0);
            Grid.SetRowSpan(colServers, 1);

            Grid.SetRow(colHero, 0);
            Grid.SetColumn(colHero, 1);

            Grid.SetRow(colRight, 0);
            Grid.SetColumn(colRight, 2);
            colRight.ColumnDefinitions = ColumnDefinitions.Parse("*");
            colRight.RowDefinitions = RowDefinitions.Parse("*,Auto");
            colRight.ColumnSpacing = 0;
            colRight.RowSpacing = 14;
            colRight.MaxHeight = double.PositiveInfinity;

            Grid.SetRow(cardSubscription, 0);
            Grid.SetColumn(cardSubscription, 0);
            Grid.SetRow(panelTrafficHost, 1);
            Grid.SetColumn(panelTrafficHost, 0);
        }
        else // Narrow (< 960, e.g. 860..959)
        {
            homeRootGrid.ColumnDefinitions = ColumnDefinitions.Parse("260,*");
            homeRootGrid.RowDefinitions = RowDefinitions.Parse("*,Auto");
            homeRootGrid.ColumnSpacing = 10;
            homeRootGrid.RowSpacing = 10;

            Grid.SetRow(colServers, 0);
            Grid.SetColumn(colServers, 0);
            Grid.SetRowSpan(colServers, 2);

            Grid.SetRow(colHero, 0);
            Grid.SetColumn(colHero, 1);

            Grid.SetRow(colRight, 1);
            Grid.SetColumn(colRight, 1);
            colRight.ColumnDefinitions = ColumnDefinitions.Parse("*,*");
            colRight.RowDefinitions = RowDefinitions.Parse("Auto");
            colRight.ColumnSpacing = 10;
            colRight.RowSpacing = 0;
            colRight.MaxHeight = 220;

            Grid.SetRow(cardSubscription, 0);
            Grid.SetColumn(cardSubscription, 0);
            Grid.SetRow(panelTrafficHost, 0);
            Grid.SetColumn(panelTrafficHost, 1);
        }
    }

    private void RenderTrafficChart()
    {
        if (!panelTrafficHost.IsVisible || !cardTrafficExpanded.IsVisible)
        {
            return;
        }

        var width = canvasTrafficChart.Bounds.Width;
        var height = canvasTrafficChart.Bounds.Height;
        if (width <= 4 || height <= 4 || _trafficHistory.Count == 0)
        {
            polyTrafficDown.Points = new List<Avalonia.Point>();
            polyTrafficUp.Points = new List<Avalonia.Point>();
            txtTrafficPeak.Text = Loc.Get("V2F_S078");
            return;
        }

        var samples = _trafficHistory.ToArray();
        var maxBytes = samples.Max(s => Math.Max(s.Down, s.Up));
        if (maxBytes <= 0)
        {
            maxBytes = 1024;
        }
        txtTrafficPeak.Text = V2FluxTrafficSampler.FormatSpeed(maxBytes);

        var padTop = 6.0;
        var padBottom = 3.0;
        var usableHeight = Math.Max(1.0, height - padTop - padBottom);
        var stepX = TrafficHistoryCapacity <= 1 ? width : width / (TrafficHistoryCapacity - 1);
        var offsetIndex = TrafficHistoryCapacity - samples.Length;

        var downPoints = new List<Avalonia.Point>(samples.Length);
        var upPoints = new List<Avalonia.Point>(samples.Length);
        for (var i = 0; i < samples.Length; i++)
        {
            var x = (offsetIndex + i) * stepX;
            var yDown = padTop + usableHeight * (1.0 - Math.Clamp((double)samples[i].Down / maxBytes, 0.0, 1.0));
            var yUp = padTop + usableHeight * (1.0 - Math.Clamp((double)samples[i].Up / maxBytes, 0.0, 1.0));
            downPoints.Add(new Avalonia.Point(x, yDown));
            upPoints.Add(new Avalonia.Point(x, yUp));
        }

        polyTrafficDown.Points = downPoints;
        polyTrafficUp.Points = upPoints;
    }

}
