using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MC1.Windows.Services;

internal static class WindowsPackageUpdateChecks
{
    private const string Exe = "MeshCore-XCAN-x64.exe";
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Updater accepted invalid input.");
    }

    public static void Run()
    {
        Check(WindowsPackageUpdate.IsInstallPath("MeshCore-XCAN", Exe), "Public app is eligible.");
        const string separate = "MeshCore-XCAN-UpdaterPreview";
        const string updater = "MeshCore-XCAN-Updater-Preview-x64.exe";
        Check(WindowsPackageUpdate.IsInstallPath(separate, updater), "Isolated app is eligible.");
        Check(!WindowsPackageUpdate.IsInstallPath(separate, Exe) &&
            !WindowsPackageUpdate.IsInstallPath("MeshCore-XCAN", updater) &&
            !WindowsPackageUpdate.IsInstallPath("OtherPreview", updater), "App and profile must match.");
        var installed = new Version(1, 11, 0, 0);
        var offered = new Version(1, 11, 1);
        WindowsPackageUpdate.RequireUpgrade(installed, offered);
        Reject<InvalidDataException>(() => WindowsPackageUpdate.RequireUpgrade(installed, new Version(1, 10, 9)));
        Reject<InvalidDataException>(() => WindowsPackageUpdate.RequireUpgrade(installed, new Version(1, 11, 0)));

        var dir = Directory.CreateTempSubdirectory("xcan-win-update-");
        try
        {
            var zip = Path.Combine(dir.FullName, "test.zip");
            var target = Path.Combine(dir.FullName, Exe);
            var staged = Path.Combine(dir.FullName, "ready.tmp");
            File.WriteAllText(target, "original");
            File.WriteAllText(staged, "update");

            string Package(string? extra = null)
            {
                using (var archive = new ZipArchive(File.Create(zip), ZipArchiveMode.Create))
                {
                    using (var entry = archive.CreateEntry("MeshCore-XCAN/" + Exe).Open()) entry.Write("invalid"u8);
                    using (var sums = archive.CreateEntry("MeshCore-XCAN/SHA256SUMS.txt").Open())
                        sums.Write(Encoding.ASCII.GetBytes(new string('0', 64) + "  " + Exe + "\r\n"));
                    if (extra != null) archive.CreateEntry(extra);
                }
                return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));
            }

            var validHash = Package();
            var size = new FileInfo(zip).Length;
            Reject<InvalidDataException>(() => WindowsPackageUpdate.Stage(zip, validHash, offered, size - 1, dir.FullName));
            Reject<InvalidDataException>(() => WindowsPackageUpdate.Stage(zip, new string('0', 64), offered, size, dir.FullName));
            Reject<InvalidDataException>(() => WindowsPackageUpdate.Stage(zip, validHash, offered, size, dir.FullName));
            foreach (var path in new[] { "MeshCore-XCAN/../other", "MeshCore-XCAN/MESHCORE-XCAN-X64.EXE", "other/place" })
            {
                string hash = Package(path);
                Reject<InvalidDataException>(() => WindowsPackageUpdate.Stage(zip, hash, offered, null, dir.FullName));
            }
            Check(dir.GetFiles().Length == 3 && File.ReadAllText(target) == "original", "Failed updates left files behind.");

            if (OperatingSystem.IsWindows())
            {
                using var locked = File.Open(staged, FileMode.Open, FileAccess.Read, FileShare.Read);
                Reject<IOException>(() => WindowsPackageUpdate.Swap(target, staged));
                Check(File.ReadAllText(target) == "original", "The old program was not restored after a blocked move.");
            }
            string backup = WindowsPackageUpdate.Swap(target, staged);
            Check(File.ReadAllText(target) == "update" && File.ReadAllText(backup) == "original", "Swap lost the original.");
            string rejected = WindowsPackageUpdate.Swap(target, backup);
            Check(File.ReadAllText(target) == "original" && File.ReadAllText(rejected) == "update", "Rollback failed.");
            Console.WriteLine("PASS Windows update version, archive checks, replacement and rollback");
        }
        finally
        {
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    }

    // Optional integration test on Windows. Verify an official archive without ever starting its executable.
    public static void RunArchive(string zipPath, string expectedSha256, Version version)
    {
        var dir = Directory.CreateTempSubdirectory("xcan-win-archive-");
        try
        {
            var size = new FileInfo(zipPath).Length;
            var staged = WindowsPackageUpdate.Stage(zipPath, expectedSha256, version, size, dir.FullName);
            File.Delete(staged);
            Reject<InvalidDataException>(() => WindowsPackageUpdate.Stage(zipPath, expectedSha256,
                new Version(version.Major + 1, 0, 0), size, dir.FullName));
            Console.WriteLine($"PASS Windows public {version} archive accepted only for its exact version");
        }
        finally
        {
            dir.Delete();
        }
    }
}
