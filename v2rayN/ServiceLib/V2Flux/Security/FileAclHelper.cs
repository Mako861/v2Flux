#nullable enable
using System.Security.AccessControl;
using System.Security.Principal;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Restricts sensitive files and directories to the current OS user (and LocalSystem on Windows).
/// </summary>
public static class FileAclHelper
{
    private const string Tag = "FileAclHelper";

    public static void RestrictFileToCurrentUser(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                RestrictFileWindows(path);
            }
            else
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{Tag}: could not restrict file ACL: {ex.GetType().Name}");
        }
    }

    public static void RestrictDirectoryToCurrentUser(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                RestrictDirectoryWindows(path);
            }
            else
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{Tag}: could not restrict directory ACL: {ex.GetType().Name}");
        }
    }

    public static void EnsureOwnerOnlyDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        RestrictDirectoryToCurrentUser(path);
    }

    public static void WriteAllBytesOwnerOnly(string path, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(bytes);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            EnsureOwnerOnlyDirectory(dir);
        }
        var options = CreateOwnerOnlyWriteOptions(FileMode.Create);
        using (var stream = new FileStream(path, options))
        {
            stream.Write(bytes);
        }
        RestrictFileToCurrentUser(path);
    }

    public static void CreateEmptyOwnerOnlyFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            EnsureOwnerOnlyDirectory(dir);
        }
        var options = CreateOwnerOnlyWriteOptions(FileMode.CreateNew);
        using (var _ = new FileStream(path, options))
        {
        }
        RestrictFileToCurrentUser(path);
    }

    public static void CopyFileOwnerOnly(string sourcePath, string destPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destPath);
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir))
        {
            EnsureOwnerOnlyDirectory(dir);
        }
        var options = CreateOwnerOnlyWriteOptions(FileMode.CreateNew);
        using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var dest = new FileStream(destPath, options))
        {
            source.CopyTo(dest);
        }
        RestrictFileToCurrentUser(destPath);
    }

    private static FileStreamOptions CreateOwnerOnlyWriteOptions(FileMode mode)
    {
        var options = new FileStreamOptions
        {
            Mode = mode,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        return options;
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictFileWindows(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var currentUser = identity.User;
        if (currentUser is null)
        {
            return;
        }
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var info = new FileInfo(path);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule existing in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRuleSpecific(existing);
        }
        security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictDirectoryWindows(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var currentUser = identity.User;
        if (currentUser is null)
        {
            return;
        }
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var info = new DirectoryInfo(path);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule existing in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRuleSpecific(existing);
        }
        var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }
}
