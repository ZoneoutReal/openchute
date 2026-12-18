using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using OpenChute.Core;

namespace OpenChute;

internal sealed record LocalSettings(string HostId, string? Key, ChatGptSession? Session, string? PreferredConnection = null,
    DesktopPreferences? Preferences = null, IReadOnlyList<RememberedExchange>? Memories = null)
{
    internal static LocalSettings Create() => new($"urn:uuid:{Guid.NewGuid():D}", null, null);
}

internal static class SettingsStore
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenChute");
    private static readonly string DataPath = Path.Combine(DirectoryPath, "settings.bin");

    internal static LocalSettings Load()
    {
        if (!File.Exists(DataPath))
            return LocalSettings.Create();

        byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(DataPath), null, DataProtectionScope.CurrentUser);
        try
        {
            return JsonSerializer.Deserialize<LocalSettings>(data) ?? LocalSettings.Create();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    internal static void Save(LocalSettings settings)
    {
        Directory.CreateDirectory(DirectoryPath);
        string temporary = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(settings);
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
            File.Move(temporary, DataPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
