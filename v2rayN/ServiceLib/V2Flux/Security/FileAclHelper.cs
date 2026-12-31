#nullable enable
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Restricts sensitive files and directories to the current OS user (or strictly
/// BUILTIN\Administrators + NT AUTHORITY\SYSTEM + High Mandatory Level on Windows when elevated).
/// </summary>
public static class FileAclHelper
{
    private const string Tag = "FileAclHelper";
    private const uint SddlRevision1 = 1;
    private const uint SeFileObject = 1;
    private const uint LabelSecurityInformation = 0x00000010;
    private const string HighMicFileSddl = "S:(ML;;NRNW;;;HI)";
    private const string HighMicDirSddl = "S:(ML;OICI;NRNW;;;HI)";
    private const string HighMicWriteOnlyFileSddl = "S:(ML;;NW;;;HI)";
    private const string HighMicWriteOnlyDirSddl = "S:(ML;OICI;NW;;;HI)";

    public static bool IsCurrentProcessAdministrator()
    {
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        return Environment.IsPrivilegedProcess;
    }

    /// <summary>
    /// Applies startup hardening recursively to guiConfigs/ (Admin+SYSTEM + High MIC on Windows when elevated;
    /// 0700/0600 on Unix) and bin/ (Owner=Administrators, write-locked to Admin+SYSTEM + High MIC NO_WRITE_UP
    /// on Windows; 0755 and no group/other write on Unix). Skips symlinks and reparse points.
    /// Intentionally leaves guiLogs/ and binConfigs/v2flux-archive/ readable by regular users.
    /// </summary>
    public static void ApplyStartupDirectoryProtection(string configDir, string binDir)
    {
        if (!IsCurrentProcessAdministrator())
        {
            return;
        }
        ApplyRecursiveConfigProtection(configDir);
        ApplyRecursiveBinariesProtection(binDir);
    }

    internal static void ApplyRecursiveConfigProtection(string configDir)
    {
        if (string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir) || IsReparsePoint(configDir))
        {
            return;
        }
        RestrictDirectoryToCurrentUser(configDir);
        foreach (var entry in EnumerateSafeEntries(configDir))
        {
            if (Directory.Exists(entry))
            {
                RestrictDirectoryToCurrentUser(entry);
            }
            else if (File.Exists(entry))
            {
                RestrictFileToCurrentUser(entry);
            }
        }
    }

    internal static void ApplyRecursiveBinariesProtection(string binDir)
    {
        if (string.IsNullOrWhiteSpace(binDir) || !Directory.Exists(binDir) || IsReparsePoint(binDir))
        {
            return;
        }
        RestrictBinariesDirectory(binDir);
        foreach (var entry in EnumerateSafeEntries(binDir))
        {
            if (Directory.Exists(entry))
            {
                RestrictBinariesDirectory(entry);
            }
            else if (File.Exists(entry))
            {
                RestrictBinaryFile(entry);
            }
        }
    }

    public static void RestrictBinaryFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || IsReparsePoint(filePath))
        {
            return;
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!IsCurrentProcessAdministrator())
                {
                    return;
                }
                RestrictBinaryFileWindows(filePath);
            }
            else if (Environment.IsPrivilegedProcess)
            {
                var current = File.GetUnixFileMode(filePath);
                var hardened = (current | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead)
                    & ~(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);
                File.SetUnixFileMode(filePath, hardened);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{Tag}: could not restrict binary file ACL: {ex.GetType().Name}");
        }
    }

    private static IEnumerable<string> EnumerateSafeEntries(string rootDir)
    {
        var pending = new Stack<string>();
        pending.Push(rootDir);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateFileSystemEntries(current);
            }
            catch
            {
                continue;
            }
            foreach (var child in children)
            {
                if (IsReparsePoint(child))
                {
                    continue;
                }
                yield return child;
                if (Directory.Exists(child))
                {
                    pending.Push(child);
                }
            }
        }
    }

    internal static bool IsReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    public static void RestrictBinariesDirectory(string binDir)
    {
        if (string.IsNullOrWhiteSpace(binDir) || !Directory.Exists(binDir) || IsReparsePoint(binDir))
        {
            return;
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!IsCurrentProcessAdministrator())
                {
                    return;
                }
                RestrictBinariesWindows(binDir);
            }
            else if (Environment.IsPrivilegedProcess)
            {
                File.SetUnixFileMode(
                    binDir,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{Tag}: could not restrict binaries directory ACL: {ex.GetType().Name}");
        }
    }

    public static void RestrictFileToCurrentUser(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || IsReparsePoint(path))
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
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path) || IsReparsePoint(path))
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
        var info = new FileInfo(path);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule existing in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRuleSpecific(existing);
        }

        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        if (IsCurrentProcessAdministrator())
        {
            // Under UAC Split Token, non-admin processes share the same User SID.
            // Grant only BUILTIN\Administrators (DENY_ONLY in Medium tokens) and SYSTEM.
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            ApplyFileSecurityWithOwner(info, security, adminsSid);
            TrySetHighMandatoryLabel(path, HighMicFileSddl);
            return;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var currentUser = identity.User;
        if (currentUser is null)
        {
            return;
        }
        security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictDirectoryWindows(string path)
    {
        var info = new DirectoryInfo(path);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule existing in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRuleSpecific(existing);
        }

        var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        if (IsCurrentProcessAdministrator())
        {
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
            ApplyDirectorySecurityWithOwner(info, security, adminsSid);
            TrySetHighMandatoryLabel(path, HighMicDirSddl);
            return;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var currentUser = identity.User;
        if (currentUser is null)
        {
            return;
        }
        security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictBinariesWindows(string binDir)
    {
        var info = new DirectoryInfo(binDir);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule existing in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRuleSpecific(existing);
        }

        var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(usersSid, FileSystemRights.ReadAndExecute, flags, PropagationFlags.None, AccessControlType.Allow));
        ApplyDirectorySecurityWithOwner(info, security, adminsSid);
        TrySetHighMandatoryLabel(binDir, HighMicWriteOnlyDirSddl);
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictBinaryFileWindows(string filePath)
    {
        var info = new FileInfo(filePath);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule existing in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRuleSpecific(existing);
        }

        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(usersSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        ApplyFileSecurityWithOwner(info, security, adminsSid);
        TrySetHighMandatoryLabel(filePath, HighMicWriteOnlyFileSddl);
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyFileSecurityWithOwner(FileInfo info, FileSecurity security, SecurityIdentifier ownerSid)
    {
        try
        {
            security.SetOwner(ownerSid);
            info.SetAccessControl(security);
        }
        catch (PrivilegeNotHeldException)
        {
            var daclOnly = info.GetAccessControl();
            daclOnly.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (FileSystemAccessRule existing in daclOnly.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                daclOnly.RemoveAccessRuleSpecific(existing);
            }
            foreach (FileSystemAccessRule desired in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
            {
                daclOnly.AddAccessRule(desired);
            }
            info.SetAccessControl(daclOnly);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyDirectorySecurityWithOwner(DirectoryInfo info, DirectorySecurity security, SecurityIdentifier ownerSid)
    {
        try
        {
            security.SetOwner(ownerSid);
            info.SetAccessControl(security);
        }
        catch (PrivilegeNotHeldException)
        {
            var daclOnly = info.GetAccessControl();
            daclOnly.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (FileSystemAccessRule existing in daclOnly.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                daclOnly.RemoveAccessRuleSpecific(existing);
            }
            foreach (FileSystemAccessRule desired in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
            {
                daclOnly.AddAccessRule(desired);
            }
            info.SetAccessControl(daclOnly);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void TrySetHighMandatoryLabel(string path, string sddl)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SddlRevision1, out var sd, out _))
        {
            Logging.SaveLog($"{Tag}: ConvertStringSecurityDescriptor failed (err={Marshal.GetLastWin32Error()})");
            return;
        }
        try
        {
            if (!GetSecurityDescriptorSacl(sd, out var saclPresent, out var pSacl, out _) || !saclPresent)
            {
                return;
            }
            var status = SetNamedSecurityInfoW(path, SeFileObject, LabelSecurityInformation, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, pSacl);
            if (status != 0)
            {
                Logging.SaveLog($"{Tag}: SetNamedSecurityInfoW High MIC failed (status={status})");
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{Tag}: could not apply High MIC label: {ex.GetType().Name}");
        }
        finally
        {
            LocalFree(sd);
        }
    }

    [SupportedOSPlatform("windows")]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSdRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [SupportedOSPlatform("windows")]
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetSecurityDescriptorSacl(
        IntPtr pSecurityDescriptor,
        out bool lpbSaclPresent,
        out IntPtr pSacl,
        out bool lpbSaclDefaulted);

    [SupportedOSPlatform("windows")]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint SetNamedSecurityInfoW(
        string pObjectName,
        uint objectType,
        uint securityInfo,
        IntPtr psidOwner,
        IntPtr psidGroup,
        IntPtr pDacl,
        IntPtr pSacl);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
