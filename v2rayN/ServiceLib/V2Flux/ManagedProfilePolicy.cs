using ServiceLib.Models.Entities;

namespace ServiceLib.V2Flux;

/// <summary>
/// Recognizes the persisted managed profile and subscription independently of the registered runtime host.
/// </summary>
public static class ManagedProfilePolicy
{
    public static bool IsManagedProfile(ProfileItem? profile)
        => profile?.PreSocksPort == V2FluxConstants.PreSocksSentinel;

    public static bool IsManagedSubscription(SubItem? subscription)
        => subscription?.PreSocksPort == V2FluxConstants.PreSocksSentinel;
}
