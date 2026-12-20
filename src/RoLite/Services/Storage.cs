using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RoLite.Models;

namespace RoLite.Services;

/// <summary>
/// Accounts are stored as JSON encrypted with Windows DPAPI (CurrentUser scope):
/// only the Windows user who saved the file can decrypt it.
/// Files live in %APPDATA%\RoLite, or next to the exe if a file named "portable" sits beside it.
/// </summary>
public static class Storage
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RoLite.accounts.v1");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static readonly JsonSerializerOptions JsonPretty = new() { WriteIndented = true };

    public static string DataDir { get; } = ResolveDataDir();
    private static string AccountsPath => Path.Combine(DataDir, "accounts.dat");
    private static string SettingsPath => Path.Combine(DataDir, "settings.json");

    private static string ResolveDataDir()
    {
        var exeDir = AppContext.BaseDirectory;
        var dir = File.Exists(Path.Combine(exeDir, "portable"))
            ? exeDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RoLite");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed class AccountFile
    {
        public int Version { get; set; } = 1;
        public List<Account> Accounts { get; set; } = new();
    }

    public static List<Account> LoadAccounts()
    {
        if (!File.Exists(AccountsPath)) return new();

        var bytes = File.ReadAllBytes(AccountsPath);
        byte[] plain;
        try
        {
            plain = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException(
                "accounts.dat could not be decrypted. It was probably saved by a different Windows user or PC.", ex);
        }

        var file = JsonSerializer.Deserialize<AccountFile>(plain, Json) ?? new AccountFile();
        CryptographicOperations.ZeroMemory(plain);
        return file.Accounts;
    }

    public static void SaveAccounts(IEnumerable<Account> accounts)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(new AccountFile { Accounts = accounts.ToList() }, Json);
        var cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
        CryptographicOperations.ZeroMemory(plain);
        WriteAtomic(AccountsPath, cipher, keepBackup: true);
    }

    public static Settings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new Settings();
        }
        catch { /* fall back to defaults on a corrupt settings file */ }
        return new Settings();
    }

    public static void SaveSettings(Settings s) =>
        WriteAtomic(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(s, JsonPretty), keepBackup: false);

    /// <summary>Moves an unreadable accounts file aside so a fresh one can be written without destroying it.</summary>
    public static string QuarantineAccounts()
    {
        var dest = AccountsPath + $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
        File.Move(AccountsPath, dest);
        return dest;
    }

    private static void WriteAtomic(string path, byte[] data, bool keepBackup)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        if (keepBackup && File.Exists(path))
            File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
        else
            File.Move(tmp, path, overwrite: true);
    }
}
