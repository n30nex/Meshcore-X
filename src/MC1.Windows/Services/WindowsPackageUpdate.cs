using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using MC1.Core.Services;

namespace MC1.Windows.Services;

/// <summary>Applies the public Windows portable build after the user agrees to restart.</summary>
internal static class WindowsPackageUpdate
{
    private const string Product = "MeshCore-XCAN";
    private const string Executable = Product + "-x64.exe";
    private const int MaxArchiveBytes = 300 * 1024 * 1024;
    private const int MaxExecutableBytes = 512 * 1024 * 1024;
    private static readonly string? Current = Environment.ProcessPath;
    private static string? _previous;

    internal static bool IsInstallPath(string profile, string executable)
    {
        string? expected = profile switch
        {
            Product => Executable,
            AppPaths.UpdaterProfile => AppPaths.UpdaterExecutable,
            _ => null
        };
        return expected != null && string.Equals(Path.GetFileName(executable), expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSupported
    {
        get
        {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
                Current == null || !IsInstallPath(AppPaths.ActiveProfile, Current) ||
                Current.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
                    && IsRegular(Current) && !IsLink(Path.GetDirectoryName(Current)!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static bool IsRegular(string path) => File.Exists(path) && !IsLink(path);

    internal static string Apply(string zipPath, string expectedSha256, Version version, long? expectedSize = null)
    {
        if (!IsSupported || _previous != null) throw new InvalidOperationException("Use the portable ZIP to update this installation.");
        var current = typeof(WindowsPackageUpdate).Assembly.GetName().Version!;
        RequireUpgrade(current, version);
        var folder = Path.GetDirectoryName(Current!)!;
        var staged = Stage(zipPath, expectedSha256, version, expectedSize, folder);
        try { return _previous = Swap(Current!, staged); }
        catch { TryClean(staged); throw; }
    }

    internal static void Rollback(string backup)
    {
        if (_previous == null || backup != _previous) throw new InvalidOperationException("No matching update to restore.");
        var failed = Swap(Current!, backup);
        _previous = null;
        TryClean(failed);
    }

    internal static void RequireUpgrade(Version installed, Version offered)
    {
        if (offered.Build < 0 || offered.Revision > 0 ||
            new Version(offered.Major, offered.Minor, offered.Build) <= new Version(installed.Major, installed.Minor, installed.Build))
            throw new InvalidDataException("The update must be newer than the installed version.");
    }

    // No archive paths reach the filesystem. A single read handle pins the ZIP from verification through extraction.
    internal static string Stage(string zipPath, string expectedSha256, Version version, long? expectedSize, string folder)
    {
        if (!IsRegular(zipPath)) throw new InvalidDataException("Missing or linked update package.");
        using var package = File.OpenRead(zipPath);
        if (package.Length is <= 0 or > MaxArchiveBytes || (expectedSize.HasValue && package.Length != expectedSize.Value) ||
            !Matches(package, expectedSha256)) throw new InvalidDataException("The downloaded update changed.");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            string name = entry.FullName;
            if (!name.StartsWith(Product + "/", StringComparison.Ordinal) || name.Contains('\\') || name.Contains(':') ||
                name.Split('/').Any(p => p.Length == 0 || p.EndsWith('.') || p.EndsWith(' ')) ||
                (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000 || !names.Add(name))
                throw new InvalidDataException("Unexpected Windows package layout.");
        }

        var exe = archive.GetEntry(Product + "/" + Executable);
        var sums = archive.GetEntry(Product + "/SHA256SUMS.txt");
        if (exe == null || exe.Length is <= 0 or > MaxExecutableBytes ||
            sums == null || sums.Length is <= 0 or > 1048576)
            throw new InvalidDataException("Missing or oversized Windows update files.");

        var bytes = new byte[sums.Length];
        using (var reader = sums.Open()) reader.ReadExactly(bytes);
        var lines = Encoding.UTF8.GetString(bytes).Split('\n').Select(s => s.TrimEnd('\r'))
            .Where(s => s.EndsWith("  " + Executable, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (lines.Length != 1 || lines[0].Length != 66 + Executable.Length)
            throw new InvalidDataException("Missing or duplicated executable checksum.");

        var staged = Path.Combine(folder, $".xcan-update-{Guid.NewGuid():N}.tmp");
        var writer = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (writer)
            using (var input = exe.Open())
            {
                var buffer = new byte[81920];
                for (long remaining = exe.Length; remaining > 0;)
                {
                    int count = (int)Math.Min(buffer.Length, remaining);
                    input.ReadExactly(buffer.AsSpan(0, count));
                    writer.Write(buffer, 0, count);
                    remaining -= count;
                }
                if (input.ReadByte() != -1) throw new InvalidDataException("Incorrect executable size.");
                writer.Flush(flushToDisk: true);
            }
            using var output = File.OpenRead(staged);
            if (!Matches(output, lines[0][..64])) throw new InvalidDataException("The executable checksum does not match.");
            output.Position = 0;
            using var image = new PEReader(output, PEStreamOptions.LeaveOpen);
            if (image.PEHeaders.CoffHeader.Machine != Machine.Amd64)
                throw new InvalidDataException("Expected the Windows x64 application.");
            var info = FileVersionInfo.GetVersionInfo(staged);
            if (info.ProductName != Product || info.OriginalFilename != "MeshCoreOne.dll" ||
                info.FileVersion != version.ToString(3) + ".0" ||
                !Regex.IsMatch(info.ProductVersion ?? "", "^" + Regex.Escape(version.ToString(3)) + @"-xcan\.\d+\+[0-9a-f]{40}\z"))
                throw new InvalidDataException("The executable does not match the selected public release.");
            return staged;
        }
        catch
        {
            TryClean(staged);
            throw;
        }
    }

    private static bool Matches(Stream input, string digest) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(input)), digest, StringComparison.OrdinalIgnoreCase);

    private static void TryClean(string path)
    {
        try { if (IsRegular(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // A running Windows image can be renamed but cannot be overwritten. Both moves stay on the same volume.
    internal static string Swap(string target, string staged)
    {
        if (Path.GetDirectoryName(staged) != Path.GetDirectoryName(target) || !IsRegular(target) || !IsRegular(staged))
            throw new IOException("Both update files must be regular files in the installation folder.");
        var backup = Path.Combine(Path.GetDirectoryName(target)!, $"MeshCore-XCAN-previous-{Guid.NewGuid():N}.exe");
        File.Move(target, backup);
        try { File.Move(staged, target); }
        catch
        {
            File.Move(backup, target);
            throw;
        }
        return backup;
    }
}
