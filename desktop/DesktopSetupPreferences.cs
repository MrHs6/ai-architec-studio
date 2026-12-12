using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Studio;

internal sealed class DesktopSetupPreferences
{
    private readonly string folder;
    private readonly byte[] entropy;

    internal DesktopSetupPreferences(string? root = null)
    {
        entropy = SHA256.HashData(Encoding.UTF8.GetBytes("Archi-Tec Studio local preferences"));
        folder = Path.Combine(root ?? DesktopCredentialStore.Folder, "LocalStudio");
    }

    private string TermsFile => Path.Combine(folder, "terms.bin");
    internal bool TermsAccepted => DesktopCredentialStore.Read(TermsFile, entropy) is [1];
    internal void AcceptTerms() => DesktopCredentialStore.Write(TermsFile, [1], entropy);

    private string KeyFile => Path.Combine(folder, "openrouter.bin");
    private string ModelsFile => Path.Combine(folder, "models.bin");

    internal string LoadKey() => DesktopCredentialStore.Read(KeyFile, entropy) is { } key
        ? Encoding.UTF8.GetString(key) : "";

    internal void Remember(string key) => DesktopCredentialStore.Write(KeyFile, Encoding.UTF8.GetBytes(key), entropy);
    internal void ForgetKey() => DesktopCredentialStore.Remove(KeyFile);

    internal Preferences.Models ReadModels()
    {
        try
        {
            if (DesktopCredentialStore.Read(ModelsFile, entropy) is { } data &&
                JsonSerializer.Deserialize<Preferences.Models>(data) is { Chat: not null, Build: not null } models)
                return models;
        }
        catch (JsonException) { }
        return new("", "");
    }

    internal void SaveModels(Preferences.Models models) =>
        DesktopCredentialStore.Write(ModelsFile, JsonSerializer.SerializeToUtf8Bytes(models), entropy);
}

internal static class DesktopCredentialStore
{
    internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AIArchiTec", "Studio Preview", "Preferences");

    internal static byte[]? Read(string path, byte[] entropy)
    {
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length is <= 0 or > 16384) return null;
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            return ProtectedData.Unprotect(bytes, entropy, DataProtectionScope.CurrentUser);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return null; }
    }

    internal static void Write(string path, byte[] value, byte[] entropy)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(value, entropy, DataProtectionScope.CurrentUser));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
    }
}
