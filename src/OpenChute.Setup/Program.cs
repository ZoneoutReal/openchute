using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OpenChute.Setup;

internal static class Program
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenChute";
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenChute");
    private static readonly string Versions = Path.Combine(Root, "versions");
    private static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenChute", "setup.log");
    private static bool silent;

    [STAThread]
    public static int Main(string[] args)
    {
        silent = args.Any(arg => arg.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        string self = Environment.ProcessPath ?? throw new InvalidOperationException("Setup executable is unavailable.");
        int worker = Array.FindIndex(args, arg => arg.Equals("--uninstall-worker", StringComparison.OrdinalIgnoreCase));
        bool uninstall = worker >= 0 || args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase) ||
            Path.GetFileName(self).Equals("Uninstall.exe", StringComparison.OrdinalIgnoreCase);
        try
        {
            if (worker >= 0)
            {
                if (worker + 1 >= args.Length || !int.TryParse(args[worker + 1], out int parent) ||
                    !SamePath(Path.GetDirectoryName(self)!, Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)) ||
                    !Path.GetFileName(self).StartsWith("OpenChute-uninstall-", StringComparison.Ordinal))
                    throw new InvalidOperationException("Invalid uninstall worker.");
                WaitForParent(parent);
            }
            else
            {
                if (!silent && !Confirm(uninstall ? "Remove OpenChute from this Windows account? Your saved settings will remain."
                    : "Install or update OpenChute for this Windows account?"))
                    return 0;

                // A single-file .NET executable may lazily load bundled assemblies.
                // Run the actual uninstall from a temporary copy after this image exits,
                // so removing the installed image never interrupts the native runtime.
                if (uninstall && SamePath(self, Path.Combine(Root, "Uninstall.exe")))
                {
                    string temporary = Path.Combine(Path.GetTempPath(), $"OpenChute-uninstall-{Guid.NewGuid():N}.exe");
                    File.Copy(self, temporary);
                    var start = new ProcessStartInfo(temporary) { UseShellExecute = false };
                    start.ArgumentList.Add("--uninstall-worker");
                    start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    if (silent) start.ArgumentList.Add("/S");
                    try
                    {
                        using var child = Process.Start(start) ??
                            throw new InvalidOperationException("The uninstall worker could not start.");
                    }
                    catch
                    {
                        DeleteFileIfPossible(temporary);
                        throw;
                    }
                    return 0;
                }
            }

            using var setupLock = new Mutex(false, @"Local\OpenChuteInstaller");
            using var appLock = new Mutex(false, @"Local\OpenChute");
            if (!Acquire(setupLock))
                throw new InvalidOperationException("Another OpenChute setup is running.");
            try
            {
                if (!Acquire(appLock))
                    throw new InvalidOperationException("Close OpenChute before continuing.");
                try
                {
                    Log(uninstall ? "Uninstall started." : "Install started.");
                    if (uninstall)
                        Uninstall();
                    else
                        Install(self);
                    Log("Completed successfully.");
                }
                finally { appLock.ReleaseMutex(); }
            }
            finally { setupLock.ReleaseMutex(); }

            // The app mutex must be released before offering to launch the new version.
            if (!silent)
            {
                if (uninstall)
                    MessageBoxW(0, "OpenChute was removed. Your saved settings are available for a future installation.",
                        "OpenChute", 0x40);
                else if (Confirm("OpenChute is ready. Start it now?"))
                {
                    using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
                    if (key?.GetValue("CurrentVersionPath") is string path && IsInstalledVersion(path))
                        Process.Start(new ProcessStartInfo(Path.Combine(path, "OpenChute.exe")) { UseShellExecute = true });
                }
            }
            return 0;
        }
        catch (Exception error)
        {
            Log($"Failed: {error}");
            if (!silent)
                MessageBoxW(0, $"OpenChute setup could not finish. {error.Message}", "OpenChute Setup", 0x10);
            return 1;
        }
    }

    private static bool Acquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private static bool Confirm(string message) =>
        MessageBoxW(0, message, "OpenChute Setup", 0x24) == 6;

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {message}\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Install(string self)
    {
        string rid = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "win-x64",
            Architecture.Arm64 => "win-arm64",
            _ => throw new InvalidOperationException("OpenChute requires 64-bit Windows.")
        };
        if (RuntimeInformation.ProcessArchitecture != RuntimeInformation.OSArchitecture)
            throw new InvalidOperationException("Download the setup executable for your Windows architecture.");

        string version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
        string name = $"OpenChute-{version}-{rid}";
        string final = Path.Combine(Versions, $"{version}-{rid}");
        VerifyDirectory(Root);
        VerifyDirectory(Versions);
        Directory.CreateDirectory(Versions);
        VerifyDirectory(final);
        string stage = Path.Combine(Versions, $".stage-{version}-{rid}");
        string backup = Path.Combine(Versions, $".backup-{version}-{rid}");
        VerifyDirectory(stage);
        VerifyDirectory(backup);

        // If a previous install was interrupted during the directory rename, restore
        // its complete version before attempting a new staged extraction.
        if (Directory.Exists(backup))
        {
            if (!Directory.Exists(final))
                Directory.Move(backup, final);
            else
                Directory.Delete(backup, recursive: true);
        }
        if (Directory.Exists(stage))
            Directory.Delete(stage, recursive: true);

        using var registration = Registry.CurrentUser.CreateSubKey(RegistryPath);
        var original = registration.GetValueNames().ToDictionary(
            key => key, key => (Value: registration.GetValue(key)!, Kind: registration.GetValueKind(key)));
        bool previouslyRegistered = original.Count > 0;
        string? previousPath = registration.GetValue("CurrentVersionPath") as string;
        string stagedBundle = Path.Combine(stage, name);
        var replacements = new List<(string Destination, string? Backup)>();
        bool renamedOld = false;
        bool publishedNew = false;
        try
        {
            using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("OpenChute.Payload.zip")
                ?? throw new InvalidDataException("The setup payload is missing."))
            using (var archive = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                Directory.CreateDirectory(stage);
                // ZIP extraction rejects paths outside the destination. Every entry must
                // also belong to the single expected version directory.
                if (archive.Entries.Count == 0 || archive.Entries.Any(entry =>
                    !entry.FullName.StartsWith(name + "/", StringComparison.Ordinal)))
                    throw new InvalidDataException("The setup package has an unexpected structure.");
                archive.ExtractToDirectory(stage);
            }

            string executable = Path.Combine(stagedBundle, "OpenChute.exe");
            if (!File.Exists(executable) || FileVersionInfo.GetVersionInfo(executable).FileVersion is not { } fileVersion ||
                !fileVersion.Equals(version + ".0", StringComparison.Ordinal))
                throw new InvalidDataException("The extracted executable does not match this setup version.");
            VerifyMachine(executable, rid);
            File.WriteAllText(Path.Combine(stagedBundle, "installed.marker"), $"{version}-{rid}");

            // Prepare shortcuts and the uninstaller before touching the old release.
            string preparedUninstaller = Path.Combine(stage, "Uninstall.exe");
            File.Copy(self, preparedUninstaller);
            Directory.CreateDirectory(Programs);
            string preparedLink = Path.Combine(Programs, $".OpenChute-{Guid.NewGuid():N}.lnk");
            string? preparedPrevious = null;
            if (previousPath is not null && !SamePath(previousPath, final) && IsInstalledVersion(previousPath))
            {
                preparedPrevious = Path.Combine(Programs, $".OpenChute-{Guid.NewGuid():N}.lnk");
                CreateShortcut(preparedPrevious, Path.Combine(previousPath, "OpenChute.exe"));
            }
            CreateShortcut(preparedLink, Path.Combine(final, "OpenChute.exe"));

            try
            {
                if (Directory.Exists(final))
                {
                    Directory.Move(final, backup);
                    renamedOld = true;
                }
                Directory.Move(stagedBundle, final);
                publishedNew = true;

                Replace(preparedUninstaller, Path.Combine(Root, "Uninstall.exe"), replacements);
                Replace(preparedLink, Path.Combine(Programs, "OpenChute.lnk"), replacements);
                if (preparedPrevious is not null)
                    Replace(preparedPrevious, Path.Combine(Programs, "OpenChute (previous version).lnk"), replacements);

                registration.SetValue("DisplayName", "OpenChute");
                registration.SetValue("DisplayVersion", version);
                registration.SetValue("Publisher", "OpenChute contributors");
                registration.SetValue("InstallLocation", Root);
                registration.SetValue("CurrentVersionPath", final);
                registration.SetValue("DisplayIcon", Path.Combine(final, "OpenChute.exe"));
                string command = $"\"{Path.Combine(Root, "Uninstall.exe")}\" --uninstall";
                registration.SetValue("UninstallString", command);
                registration.SetValue("QuietUninstallString", command + " /S");
                registration.SetValue("URLInfoAbout", "https://github.com/ZoneoutReal/openchute");
                registration.SetValue("NoModify", 1, RegistryValueKind.DWord);
                registration.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                registration.Flush();
            }
            finally
            {
                if (File.Exists(preparedLink)) File.Delete(preparedLink);
                if (preparedPrevious is not null && File.Exists(preparedPrevious)) File.Delete(preparedPrevious);
            }
        }
        catch
        {
            foreach (var (destination, oldFile) in replacements.AsEnumerable().Reverse())
            {
                if (oldFile is null)
                    File.Delete(destination);
                else
                    File.Move(oldFile, destination, overwrite: true);
            }
            if (publishedNew && Directory.Exists(final))
                Directory.Delete(final, recursive: true);
            if (renamedOld && Directory.Exists(backup))
                Directory.Move(backup, final);
            foreach (string key in registration.GetValueNames())
                registration.DeleteValue(key, throwOnMissingValue: false);
            foreach (var (key, old) in original)
                registration.SetValue(key, old.Value, old.Kind);
            if (!previouslyRegistered)
                Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false);
            throw;
        }
        finally
        {
            DeleteDirectoryIfPossible(stage);
        }

        foreach (var (_, oldFile) in replacements)
            if (oldFile is not null)
                DeleteFileIfPossible(oldFile);
        if (renamedOld)
            DeleteDirectoryIfPossible(backup);
        if (!IsInstalledVersion(final))
            throw new IOException("The installed version could not be verified.");
    }

    private static void DeleteDirectoryIfPossible(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { Log("A setup staging directory could not be cleaned up."); }
        catch (UnauthorizedAccessException) { Log("A setup staging directory could not be cleaned up."); }
    }

    private static void DeleteFileIfPossible(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { Log("A setup backup file could not be cleaned up."); }
        catch (UnauthorizedAccessException) { Log("A setup backup file could not be cleaned up."); }
    }

    private static void VerifyMachine(string executable, string rid)
    {
        using var file = File.OpenRead(executable);
        using var reader = new BinaryReader(file);
        if (reader.ReadUInt16() != 0x5a4d)
            throw new InvalidDataException("The extracted executable is invalid.");
        file.Position = 0x3c;
        file.Position = reader.ReadUInt32();
        if (reader.ReadUInt32() != 0x00004550 || reader.ReadUInt16() != (rid == "win-arm64" ? 0xaa64 : 0x8664))
            throw new InvalidDataException("The extracted executable has the wrong architecture.");
    }

    private static void Replace(string source, string destination, List<(string Destination, string? Backup)> replacements)
    {
        string? backup = File.Exists(destination) ? $"{destination}.backup-{Guid.NewGuid():N}" : null;
        if (backup is null)
            File.Move(source, destination);
        else
            File.Replace(source, destination, backup);
        replacements.Add((destination, backup));
    }

    private static void CreateShortcut(string path, string target)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell") ??
            throw new InvalidOperationException("Windows could not create a Start Menu shortcut.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic? link = null;
        try
        {
            link = shell.CreateShortcut(path);
            link.TargetPath = target;
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.Save();
        }
        finally
        {
            if (link is not null) Marshal.FinalReleaseComObject(link);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static bool SamePath(string left, string right) =>
        Path.GetFullPath(left).Equals(Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static bool IsInstalledVersion(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Versions, StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(path, "OpenChute.exe")) && File.Exists(Path.Combine(path, "installed.marker")) &&
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    private static void VerifyDirectory(string path)
    {
        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Setup cannot modify a redirected application directory.");
    }

    private static void WaitForParent(int id)
    {
        try
        {
            using var parent = Process.GetProcessById(id);
            if (!parent.WaitForExit(30000))
                throw new InvalidOperationException("The installed uninstaller did not exit.");
        }
        catch (ArgumentException) { } // The parent has already exited.
    }

    private static void Uninstall()
    {
        VerifyDirectory(Root);
        VerifyDirectory(Versions);
        string uninstaller = Path.Combine(Root, "Uninstall.exe");
        if (Directory.Exists(Versions))
            Directory.Delete(Versions, recursive: true);
        File.Delete(Path.Combine(Programs, "OpenChute.lnk"));
        File.Delete(Path.Combine(Programs, "OpenChute (previous version).lnk"));
        if (File.Exists(uninstaller))
            File.Delete(uninstaller);
        Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false);
        if (Directory.Exists(Root) && !Directory.EnumerateFileSystemEntries(Root).Any())
            Directory.Delete(Root);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint window, string text, string caption, uint flags);
}
