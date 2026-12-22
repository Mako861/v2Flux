using System.Diagnostics;
using System.IO.Compression;

namespace AmazTool;

internal class UpgradeApp
{
    public static void Upgrade(string fileName)
    {
        Console.WriteLine($"{Resx.Resource.StartUnzipping}\n{fileName}");

        Utils.Waiting(5);

        if (!File.Exists(fileName))
        {
            Console.WriteLine(Resx.Resource.UpgradeFileNotFound);
            Environment.ExitCode = 1;
            return;
        }

        try
        {
            using var archive = ZipFile.OpenRead(fileName);
            UpgradeFileTransaction.Apply(archive, Utils.StartupPath(), Utils.GetExePath(), StopApplication);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(Resx.Resource.FailedUpgrade + ex.Message);
            Environment.ExitCode = 1;
            return;
        }

        Console.WriteLine(Resx.Resource.Restartv2rayN);
        Utils.Waiting(2);

        Utils.StartV2RayN();
    }

    private static void StopApplication()
    {
        Console.WriteLine(Resx.Resource.TryTerminateProcess);
        var ext = OperatingSystem.IsWindows() ? ".exe" : "";
        foreach (var name in new[] { Utils.V2rayN, Utils.LegacyV2rayN })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    var path = process.MainModule?.FileName ?? "";
                    var executable = name + ext;
                    if (!path.Equals(Utils.GetPath(executable), Utils.GetPathComparison()) || process.HasExited) continue;
                    process.Kill();
                    if (!process.WaitForExit(5000)) throw new IOException("Application did not exit before the update.");
                }
            }
        }
    }
}
