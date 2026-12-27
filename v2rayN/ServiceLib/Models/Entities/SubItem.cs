namespace ServiceLib.Models.Entities;

public class SubItem : ServiceLib.V2Flux.ObservableEntityBase
{
    [PrimaryKey]
    public string Id { get => field; set => SetProperty(ref field, value); }

    public string Remarks { get => field; set => SetProperty(ref field, value); }

    public bool RemarksUserSet { get => field; set => SetProperty(ref field, value); }

    public ESubItemType SubItemType { get => field; set => SetProperty(ref field, value); }

    public string Url { get => field; set => SetProperty(ref field, value); }

    public string MoreUrl { get => field; set => SetProperty(ref field, value); }

    public bool Enabled { get => field; set => SetProperty(ref field, value); } = true;

    public string UserAgent { get => field; set => SetProperty(ref field, value); } = string.Empty;

    public string? RequestHeaders { get => field; set => SetProperty(ref field, value); }

    public int Sort { get => field; set => SetProperty(ref field, value); }

    public string? Filter { get => field; set => SetProperty(ref field, value); }

    public int AutoUpdateInterval { get => field; set => SetProperty(ref field, value); }

    public bool AutoUpdateIntervalUserSet { get => field; set => SetProperty(ref field, value); }

    public long UpdateTime { get => field; set => SetProperty(ref field, value); }

    public string? ConvertTarget { get => field; set => SetProperty(ref field, value); }

    public string? PrevProfile { get => field; set => SetProperty(ref field, value); }

    public string? NextProfile { get => field; set => SetProperty(ref field, value); }

    public int? PreSocksPort { get => field; set => SetProperty(ref field, value); }

    public bool IsV2FluxManaged { get => field; set => SetProperty(ref field, value); }

    public string? Memo { get => field; set => SetProperty(ref field, value); }

    public ECoreType? CustomCoreType { get => field; set => SetProperty(ref field, value); }

    public string? PreResolver { get => field; set => SetProperty(ref field, value); }
}
