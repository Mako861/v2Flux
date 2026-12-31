#nullable enable
namespace ServiceLib.V2Flux;

internal static class V2FluxGuiUpdate
{
    internal static List<ECoreType> GetUpdateTypes()
    {
        var types = CoreInfoManager.Instance.GetCheckUpdateCoreTypes();
        // The fork ships its own assets, independently of upstream Linux targets.
        types.Remove(ECoreType.v2rayN);
        if (RuntimeInformation.ProcessArchitecture != Architecture.X86 && !Utils.IsPackagedInstall())
            types.Insert(0, ECoreType.v2rayN);
        return types;
    }

    internal static string GetDisplayName(ECoreType coreType) =>
        coreType == ECoreType.v2rayN ? V2FluxConstants.ProductName : coreType.ToString();

    internal static CoreInfo CreateCoreInfo()
    {
        var url = $"{Global.GithubUrl}/{V2FluxConstants.UpdateRepository}/releases";
        return new CoreInfo
        {
            CoreType = ECoreType.v2rayN,
            Url = url,
            ReleaseApiUrl = url.Replace(Global.GithubUrl, Global.GithubApiUrl),
        };
    }
}
