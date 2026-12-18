using System.Diagnostics;
using System.IO;
using OpenChute.Core;

namespace OpenChute;

internal static class DesktopApps
{
    private sealed record Entry(string Id, string Name, string Executable);
    private static readonly Entry[] Entries =
    [
        new("notepad", "Notepad", "notepad.exe"),
        new("calculator", "Calculator", "calc.exe"),
        new("paint", "Paint", "mspaint.exe"),
        new("explorer", "File Explorer", "explorer.exe")
    ];

    private static string? FindExecutable(Entry entry)
    {
        foreach (string directory in new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) })
        {
            string file = Path.Combine(directory, entry.Executable);
            if (File.Exists(file))
                return file;
        }
        return null;
    }

    internal static IReadOnlyList<AppChoice> Choices() => Entries.Where(entry => FindExecutable(entry) is not null)
        .Select(entry => new AppChoice(entry.Id, entry.Name)).ToArray();

    internal static async Task<DesktopWindow?> LaunchAsync(string id, CancellationToken token)
    {
        var entry = Entries.SingleOrDefault(candidate => candidate.Id == id);
        if (entry is null || FindExecutable(entry) is not { } executable)
            return null;

        var before = DesktopWindow.Enumerate().Select(window => window.Handle).ToHashSet();
        using var launched = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(8))
        {
            token.ThrowIfCancellationRequested();
            var windows = DesktopWindow.Enumerate();
            var candidate = windows.FirstOrDefault(window => launched is not null && window.ProcessId == launched.Id)
                ?? windows.FirstOrDefault(window => !before.Contains(window.Handle) &&
                    (window.Title.Contains(entry.Name, StringComparison.OrdinalIgnoreCase) ||
                        window.ProcessName.Equals(id, StringComparison.OrdinalIgnoreCase)));
            if (candidate is not null && !WindowAutomation.IsRestricted(candidate))
                return candidate;
            await Task.Delay(150, token);
        }
        return null;
    }
}
