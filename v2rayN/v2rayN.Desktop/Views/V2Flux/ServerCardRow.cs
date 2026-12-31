#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Media;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public sealed class ServerCardRow : INotifyPropertyChanged
{
    public ProfileItemModel Profile { get; }
    public string? CountryCode { get; }
    public IImage? FlagImage { get; }
    public bool HasFlagImage => FlagImage is not null;
    public string Title { get; }
    public string Subtitle { get; }
    public bool HasSubtitle => Subtitle.Length > 0;
    public bool IsActive => Profile.IsActive;
    public string PingText { get; private set; } = "–";
    public bool HasPingDot { get; private set; }
    public bool HasUdp { get; private set; }
    public string UdpText { get; private set; } = string.Empty;
    public string UdpTooltip { get; private set; } = string.Empty;
    public IBrush UdpBgBrush { get; private set; } = Brushes.Transparent;
    public IBrush UdpBorderBrush { get; private set; } = Brushes.Gray;
    public IBrush UdpFgBrush { get; private set; } = Brushes.Gray;
    public string SpeedText => FormatSpeedDisplay(Profile.SpeedVal);
    public bool HasSpeed => !string.IsNullOrWhiteSpace(Profile.SpeedVal);
    public bool HasMetaRow => HasSubtitle || IsActive || HasUdp || HasSpeed;
    public IBrush PingDotBrush { get; private set; } = Brushes.Gray;
    public IBrush PingBgBrush { get; private set; } = Brushes.Transparent;
    public IBrush PingBorderBrush { get; private set; } = Brushes.Gray;
    public IBrush PingFgBrush { get; private set; } = Brushes.Gray;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ServerCardRow(ProfileItemModel profile, bool showSubName, Func<string, IBrush> brushResolver)
    {
        Profile = profile;
        var remark = profile.Remarks ?? string.Empty;
        CountryCode = V2FluxDisplayHelpers.ExtractCountryCode(remark);
        FlagImage = V2FluxFlagHelper.GetFlag(CountryCode);
        var cleanRemark = V2FluxDisplayHelpers.StripLeadingFlag(remark);
        Title = string.IsNullOrWhiteSpace(cleanRemark) ? (profile.Address ?? Loc.Get("V2F_S150")) : cleanRemark;

        var parts = new List<string>();
        if (profile.ConfigType != EConfigType.Custom)
        {
            parts.Add(profile.ConfigType.ToString());
        }
        if (showSubName && !string.IsNullOrWhiteSpace(profile.SubRemarks))
        {
            parts.Add(profile.SubRemarks);
        }
        Subtitle = string.Join(" · ", parts);

        UpdatePing(brushResolver);
        UpdateUdp(brushResolver);
    }

    public static string FormatSpeedDisplay(string? rawSpeed)
    {
        var trimmed = rawSpeed?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return string.Empty;
        }
        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var val)
            || decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out val))
        {
            return Loc.Format("V2F_SpeedCardVal", val.ToString("0.#", CultureInfo.InvariantCulture));
        }
        return trimmed;
    }

    public void UpdatePing(Func<string, IBrush> brushResolver)
    {
        var delay = Profile.Delay;
        if (delay > 0)
        {
            HasPingDot = true;
            PingText = Loc.Format("V2F_Latency", delay);
            if (delay < 120)
            {
                PingDotBrush = brushResolver("V2FluxSuccessBrush");
                PingBgBrush = brushResolver("V2FluxSuccessSoftBrush");
                PingBorderBrush = brushResolver("V2FluxSuccessBrush");
                PingFgBrush = brushResolver("V2FluxSuccessBrush");
            }
            else if (delay < 300)
            {
                PingDotBrush = brushResolver("V2FluxWarningBrush");
                PingBgBrush = brushResolver("V2FluxWarningSoftBrush");
                PingBorderBrush = brushResolver("V2FluxWarningBrush");
                PingFgBrush = brushResolver("V2FluxWarningBrush");
            }
            else
            {
                PingDotBrush = brushResolver("V2FluxDangerBrush");
                PingBgBrush = brushResolver("V2FluxDangerBgBrush");
                PingBorderBrush = brushResolver("V2FluxDangerBrush");
                PingFgBrush = brushResolver("V2FluxDangerBrush");
            }
        }
        else if (delay < 0)
        {
            HasPingDot = false;
            PingText = Loc.Get("V2F_Timeout");
            PingDotBrush = brushResolver("V2FluxDangerBrush");
            PingBgBrush = brushResolver("V2FluxDangerBgBrush");
            PingBorderBrush = brushResolver("V2FluxDangerBrush");
            PingFgBrush = brushResolver("V2FluxDangerBrush");
        }
        else
        {
            var rawVal = Profile.DelayVal?.Trim() ?? string.Empty;
            PingText = string.IsNullOrWhiteSpace(rawVal) ? "–" : rawVal;
            HasPingDot = false;
            PingDotBrush = brushResolver("V2FluxMutedBrush");
            PingBgBrush = brushResolver("V2FluxSurfaceSubtleBrush");
            PingBorderBrush = brushResolver("V2FluxBorderBrush");
            PingFgBrush = brushResolver("V2FluxMutedBrush");
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPingDot)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingDotBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingBgBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingBorderBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingFgBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMetaRow)));
    }

    public void UpdateUdp(Func<string, IBrush> brushResolver)
    {
        var udp = Profile.UdpDelay;
        if (udp > 0)
        {
            HasUdp = true;
            UdpText = Loc.Get("V2F_UdpOkChip");
            UdpTooltip = Loc.Format("V2F_UdpOkTip", udp);
            UdpBgBrush = brushResolver("V2FluxSuccessSoftBrush");
            UdpBorderBrush = brushResolver("V2FluxSuccessBrush");
            UdpFgBrush = brushResolver("V2FluxSuccessBrush");
        }
        else if (udp < 0)
        {
            HasUdp = true;
            UdpText = Loc.Get("V2F_UdpFailChip");
            UdpTooltip = Loc.Get("V2F_UdpFailTip");
            UdpBgBrush = brushResolver("V2FluxDangerBgBrush");
            UdpBorderBrush = brushResolver("V2FluxDangerBrush");
            UdpFgBrush = brushResolver("V2FluxDangerBrush");
        }
        else
        {
            HasUdp = false;
            UdpText = string.Empty;
            UdpTooltip = string.Empty;
            UdpBgBrush = Brushes.Transparent;
            UdpBorderBrush = Brushes.Transparent;
            UdpFgBrush = brushResolver("V2FluxMutedBrush");
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasUdp)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UdpText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UdpTooltip)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UdpBgBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UdpBorderBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UdpFgBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMetaRow)));
    }

    public void UpdateSpeed()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SpeedText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSpeed)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMetaRow)));
    }
}

