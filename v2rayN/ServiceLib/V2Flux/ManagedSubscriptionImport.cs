#nullable enable
using ServiceLib.V2Flux.Security;

namespace ServiceLib.V2Flux;

internal static class ManagedSubscriptionImport
{
    internal static async Task<int> ReplaceAsync(string data, SubItem subscription, CancellationToken token = default)
    {
        if (subscription.CustomCoreType is not null && subscription.CustomCoreType != ECoreType.Xray)
        {
            return -1;
        }
        if (!subscription.IsV2FluxManaged && subscription.CustomCoreType != ECoreType.Xray)
        {
            return -1;
        }

        List<ProfileItem> replacement = [];
        List<ProfileItem> previous = [];
        List<string> stagedPaths = [];
        var profileEx = ProfileExManager.Instance;
        Dictionary<string, int> newRanks = [];
        Dictionary<ProfileItem, JsonObject> newContents = [];
        var activeMatched = false;
        ProfileItem? active = null;
        ProfileItem? activeReplacement = null;
        var committed = false;
        try
        {
            foreach (var json in V2rayFmt.ParseManagedSubscription(data))
            {
                token.ThrowIfCancellationRequested();
                var fileName = $"{Guid.NewGuid():D}.json";
                var profile = V2rayFmt.CreateFullProfile(json, subscription.Remarks, fileName);
                if (subscription.Filter.IsNotEmpty() && !Utils.IsRegexMatch(profile.Remarks, subscription.Filter))
                {
                    continue;
                }

                profile.ConfigVersion = 4;
                profile.Subid = subscription.Id;
                profile.IsSub = true;
                profile.IsV2FluxManaged = true;
                var path = Path.GetFullPath(Utils.GetConfigPath(fileName));
                stagedPaths.Add(path);
                V2FluxSecretFiles.WriteEncryptedText(path, json.ToJsonString());
                replacement.Add(profile);
                newContents.Add(profile, json);
            }
            if (replacement.Count == 0)
            {
                return -1;
            }

            // v2Flux: resolve optional renames before taking the SQLite writer lock.
            previous = (await ConfigDbQuery.ProfileItems(subscription.Id) ?? []).Where(p => p.IsSub).ToList();
            var matches = await ManagedProfileMatcher.MatchAsync(previous, newContents);
            // All new files exist before rows can point to them. Until commit, no old rows or files change.
            await SQLiteHelper.Instance.RunInTransactionAsync(db =>
            {
                token.ThrowIfCancellationRequested();
                var dbSub = db.Find<SubItem>(subscription.Id);
                if (!SubscriptionSnapshot.Matches(subscription, dbSub))
                {
                    throw new InvalidOperationException("Subscription settings changed during refresh.");
                }
                if (dbSub is not null && dbSub.IsV2FluxManaged && dbSub.CustomCoreType is null)
                {
                    dbSub.CustomCoreType = ECoreType.Xray;
                    db.Update(dbSub);
                }
                var current = db.Table<ProfileItem>().Where(p => p.Subid == subscription.Id && p.IsSub).ToList();
                if (!ManagedProfileMatcher.SameSnapshot(previous, current))
                {
                    throw new InvalidOperationException("Subscription changed during refresh.");
                }
                active = previous.FirstOrDefault(p => p.IndexId == ConfigTextHandler.Config.IndexId);
                var maxSort = profileEx.GetMaxSort();
                foreach (var profile in replacement)
                {
                    var match = matches.GetValueOrDefault(profile);
                    // A fresh ID for the active node triggers the existing reload-on-selection-change path.
                    profile.IndexId = match is null || match == active ? Utils.GetGuid(false) : match.IndexId;
                    // v2Flux: save the replacement ID and its position atomically.
                    var rank = match is null ? 0 : profileEx.GetSort(match.IndexId);
                    if (profile.IndexId != match?.IndexId || rank == 0)
                    {
                        if (rank == 0) rank = ++maxSort;
                        var extra = db.Find<ProfileExItem>(profile.IndexId) ?? new ProfileExItem { IndexId = profile.IndexId };
                        extra.Sort = rank;
                        db.InsertOrReplace(extra);
                        newRanks.Add(profile.IndexId, rank);
                    }
                    if (match is not null && match == active)
                    {
                        activeReplacement = profile;
                        activeMatched = true;
                    }
                }
                activeReplacement ??= replacement[0];
                var retainedIds = replacement.Select(p => p.IndexId).ToHashSet(StringComparer.Ordinal);
                foreach (var profile in previous)
                {
                    db.Delete(profile);
                    if (!retainedIds.Contains(profile.IndexId))
                    {
                        db.Delete<ProfileExItem>(profile.IndexId);
                    }
                }
                foreach (var profile in replacement)
                {
                    db.Insert(profile, typeof(ProfileItem));
                }
                token.ThrowIfCancellationRequested();
            });
            committed = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"ManagedSubscriptionRefreshFailed: {ex.GetType().Name}");
            return -1;
        }
        finally
        {
            if (!committed)
            {
                foreach (var path in stagedPaths)
                {
                    DeleteManagedConfigFile(path);
                }
            }
        }

        foreach (var (id, rank) in newRanks)
        {
            profileEx.SetSort(id, rank);
        }

        if (active is not null && ConfigTextHandler.Config.IndexId == active.IndexId)
        {
            await ConfigTextHandler.SetDefaultServerIndex(activeReplacement!.IndexId);
            if (activeMatched)
            {
                await StatisticsManager.Instance.CloneServerStatItem(active.IndexId, activeReplacement.IndexId);
            }
        }

        foreach (var profile in previous)
        {
            // Only delete app-owned generated JSON files, never a path supplied as a profile address.
            if (profile.ConfigType == EConfigType.Custom && Path.GetExtension(profile.Address) == ".json"
                && Guid.TryParseExact(Path.GetFileNameWithoutExtension(profile.Address), "D", out var fileId)
                && profile.Address == $"{fileId:D}.json")
            {
                DeleteManagedConfigFile(Path.GetFullPath(Utils.GetConfigPath(profile.Address)));
            }
        }
        return replacement.Count;
    }

    private static void DeleteManagedConfigFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"ManagedSubscriptionCleanupFailed: {ex.GetType().Name}");
        }
    }
}
