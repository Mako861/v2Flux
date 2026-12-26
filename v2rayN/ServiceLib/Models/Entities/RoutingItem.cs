namespace ServiceLib.Models.Entities;

public class RoutingItem : ServiceLib.V2Flux.ObservableEntityBase
{
    public const int CurrentRuleVersion = 1;

    [PrimaryKey]
    public string Id { get => field; set => SetProperty(ref field, value); }

    public string Remarks { get => field; set => SetProperty(ref field, value); }
    public string Url { get => field; set => SetProperty(ref field, value); }
    public string RuleSet { get => field; set => SetProperty(ref field, value); }
    public int RuleNum { get => field; set => SetProperty(ref field, value); }
    public int RuleVersion { get => field; set => SetProperty(ref field, value); }
    public bool Enabled { get => field; set => SetProperty(ref field, value); } = true;
    public string CustomIcon { get => field; set => SetProperty(ref field, value); }
    public string CustomRulesetPath4Singbox { get => field; set => SetProperty(ref field, value); }
    public string DomainStrategy { get => field; set => SetProperty(ref field, value); }
    public string DomainStrategy4Singbox { get => field; set => SetProperty(ref field, value); }

    /// <summary>
    /// Outbound used for traffic that matches no rule. Empty means the proxy outbound.
    /// </summary>
    public string FinalOutboundTag { get => field; set => SetProperty(ref field, value); }

    public int Sort { get => field; set => SetProperty(ref field, value); }
    public bool IsActive { get => field; set => SetProperty(ref field, value); }
}
