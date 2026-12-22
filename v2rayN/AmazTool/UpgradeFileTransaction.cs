using System.IO.Compression;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("V2Flux.Tests")]

namespace AmazTool;

/// <summary>Stages and replaces an application package entirely on the installation volume.</summary>
internal static class UpgradeFileTransaction
{
    private sealed class Change(string destination, string candidate, string backup)
    {
        public string Destination { get; } = destination;
        public string Candidate { get; } = candidate;
        public string Backup { get; } = backup;
        public bool PreviousMoved { get; set; }
        public bool Installed { get; set; }
    }

    public static void Apply(ZipArchive archive, string installation, string updaterPath, Action stopApplication)
    {
        var staging = Path.Combine(installation, $".v2flux-upgrade-{Guid.NewGuid():N}");
        var changes = new List<Change>();
        var recoveryRequired = false;
        Directory.CreateDirectory(staging);
        try
        {
            Stage(archive, installation, updaterPath, staging, changes);
            stopApplication();
            foreach (var change in changes)
            {
                Console.WriteLine(change.Destination);
                Directory.CreateDirectory(Path.GetDirectoryName(change.Destination)!);
                if (File.Exists(change.Destination))
                {
                    if (change.Destination.Equals(updaterPath, Utils.GetPathComparison()))
                    {
                        // The running updater must rename itself in its own directory on Windows.
                        File.Delete(change.Backup);
                    }
                    File.Move(change.Destination, change.Backup);
                    change.PreviousMoved = true;
                }
                File.Move(change.Candidate, change.Destination);
                change.Installed = true;
            }
        }
        catch
        {
            recoveryRequired = !Rollback(changes);
            if (recoveryRequired)
            {
                Console.Error.WriteLine($"Recovery files retained in {staging}. Restore the previous installation before restarting.");
            }
            throw;
        }
        finally
        {
            if (!recoveryRequired)
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception ex) { Console.Error.WriteLine($"Could not remove upgrade staging: {ex.Message}"); }
            }
        }
    }

    private static void Stage(ZipArchive archive, string installation, string updaterPath, string staging, List<Change> changes)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var destinations = new HashSet<string>(comparison);
        foreach (var entry in archive.Entries)
        {
            if (entry.Name.Length == 0) continue;
            var parts = entry.FullName.Split('/');
            if (parts.Length < 2) continue; // Preserve the upstream one-level package layout.
            if (parts.Any(part => part.Length == 0 || part is "." or ".." || part.Contains('\\') || part.Contains(':'))
                || parts.Skip(1).Any(part => part.ToLowerInvariant() is "secrets" or ".env" or "private" or "ssh-keys" or "credentials.json"))
            {
                throw new InvalidDataException($"Invalid package entry: {entry.FullName}");
            }
            var relative = Path.Combine(parts[1..]);
            var destination = Path.GetFullPath(Path.Combine(installation, relative));
            if (!Utils.IsPathUnderDirectory(installation, destination) || !destinations.Add(destination)
                || destination.Equals(updaterPath + ".tmp", Utils.GetPathComparison()))
            {
                throw new InvalidDataException($"Invalid or duplicate package destination: {entry.FullName}");
            }
            var top = parts[1];
            if (top.Equals("bin", StringComparison.OrdinalIgnoreCase) && File.Exists(destination)) continue;
            if (Directory.Exists(destination)) throw new IOException($"Package file conflicts with a directory: {relative}");
            if (top.Equals("guiConfigs", StringComparison.OrdinalIgnoreCase) || top.Equals("binConfigs", StringComparison.OrdinalIgnoreCase)
                || top.Equals("guiNConfig.json", StringComparison.OrdinalIgnoreCase) || top.Equals("guiNDB.db", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Package must not replace user data: {relative}");
            }

            var candidate = Path.Combine(staging, $"new-{changes.Count}");
            var backup = destination.Equals(updaterPath, Utils.GetPathComparison()) ? updaterPath + ".tmp" : Path.Combine(staging, $"old-{changes.Count}");
            entry.ExtractToFile(candidate);
            changes.Add(new Change(destination, candidate, backup));
        }
        if (changes.Count == 0) throw new InvalidDataException("Application package contains no update files.");
    }

    private static bool Rollback(List<Change> changes)
    {
        var success = true;
        foreach (var change in Enumerable.Reverse(changes))
        {
            try
            {
                if (change.Installed) File.Delete(change.Destination);
                if (change.PreviousMoved) File.Move(change.Backup, change.Destination);
            }
            catch (Exception ex)
            {
                success = false;
                Console.Error.WriteLine($"Could not restore {change.Destination}: {ex.Message}");
            }
        }
        return success;
    }
}
