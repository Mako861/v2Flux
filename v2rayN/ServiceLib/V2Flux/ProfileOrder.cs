#nullable enable
namespace ServiceLib.V2Flux;

internal static class ProfileOrder
{
    internal static async Task SaveAsync(List<ProfileItemModel> profiles, EServerColName name)
    {
        // Keep unavailable test results at the end and give every row its own rank.
        profiles = name switch
        {
            EServerColName.DelayVal => profiles.OrderBy(item => item.Delay <= 0).ToList(),
            EServerColName.SpeedVal => profiles.OrderBy(item => item.Speed <= 0).ToList(),
            _ => profiles,
        };
        for (var i = 0; i < profiles.Count; i++)
        {
            ProfileExManager.Instance.SetSort(profiles[i].IndexId, (i + 1) * 10);
        }
        await ProfileExManager.Instance.SaveTo();
    }
}
