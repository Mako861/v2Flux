#nullable enable
namespace ServiceLib.V2Flux;

internal static class SubscriptionSnapshot
{
    internal static Task RecordAttemptAsync(SubItem expected, long timestamp)
    {
        return SQLiteHelper.Instance.RunInTransactionAsync(db =>
        {
            var current = db.Find<SubItem>(expected.Id);
            if (Matches(expected, current) && current!.UpdateTime < timestamp)
                db.Execute("UPDATE SubItem SET UpdateTime = ? WHERE Id = ?", timestamp, expected.Id);
        });
    }

    internal static Task RecordAutoUpdateIntervalIfUnsetAsync(SubItem expected, int minutes)
    {
        if (minutes <= 0)
        {
            return Task.CompletedTask;
        }
        return SQLiteHelper.Instance.RunInTransactionAsync(db =>
        {
            var current = db.Find<SubItem>(expected.Id);
            if (Matches(expected, current) && SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(current!, minutes))
            {
                db.Execute("UPDATE SubItem SET AutoUpdateInterval = ? WHERE Id = ?", minutes, expected.Id);
            }
        });
    }

    internal static Task RecordProfileTitleIfUnsetAsync(SubItem expected, string profileTitle)
    {
        var title = profileTitle?.Trim();
        if (string.IsNullOrEmpty(title))
        {
            return Task.CompletedTask;
        }
        return SQLiteHelper.Instance.RunInTransactionAsync(db =>
        {
            var current = db.Find<SubItem>(expected.Id);
            if (Matches(expected, current) && SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(current!, title))
            {
                db.Execute("UPDATE SubItem SET Remarks = ? WHERE Id = ?", title, expected.Id);
            }
        });
    }

    internal static bool Matches(SubItem expected, SubItem? current)
    {
        return current is not null
            && string.Equals(current.Id, expected.Id, StringComparison.Ordinal)
            && current.SubItemType == expected.SubItemType
            && current.Enabled == expected.Enabled
            && current.Remarks == expected.Remarks
            && current.RemarksUserSet == expected.RemarksUserSet
            && string.Equals(current.Url, expected.Url, StringComparison.Ordinal)
            && string.Equals(current.MoreUrl, expected.MoreUrl, StringComparison.Ordinal)
            && string.Equals(current.UserAgent, expected.UserAgent, StringComparison.Ordinal)
            && string.Equals(current.RequestHeaders, expected.RequestHeaders, StringComparison.Ordinal)
            && string.Equals(current.Filter, expected.Filter, StringComparison.Ordinal)
            && string.Equals(current.ConvertTarget, expected.ConvertTarget, StringComparison.Ordinal)
            && string.Equals(current.PreResolver, expected.PreResolver, StringComparison.Ordinal)
            && current.PreSocksPort == expected.PreSocksPort
            && current.AutoUpdateIntervalUserSet == expected.AutoUpdateIntervalUserSet
            && current.IsV2FluxManaged == expected.IsV2FluxManaged
            && current.CustomCoreType == expected.CustomCoreType
            && string.Equals(current.PrevProfile, expected.PrevProfile, StringComparison.Ordinal)
            && string.Equals(current.NextProfile, expected.NextProfile, StringComparison.Ordinal);
    }
}
