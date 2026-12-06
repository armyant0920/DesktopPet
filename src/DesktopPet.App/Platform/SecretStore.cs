using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DesktopPet.App.Platform;

/// <summary>
/// 金鑰（API 的 Token、密碼）：HTTP 步驟用 <c>{secret:名稱}</c> 拿。
/// 用 Windows 的資料保護（DPAPI，目前使用者）加密，存在 %LOCALAPPDATA%\DesktopPet\secrets.json：
/// 只有這台電腦上的你解得開；不在 flows.json 裡，所以匯出、分享流程時不會帶出去。
/// </summary>
internal static class SecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DesktopPet.secret.v1");
    private static readonly object Gate = new();
    private static Dictionary<string, string>? _cache;

    public static string FilePath => Path.Combine(AppPaths.LocalData, "secrets.json");

    /// <summary>所有金鑰的名稱（不含值）。</summary>
    public static List<string> Names()
    {
        lock (Gate) return Load().Keys.OrderBy(k => k, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static bool Has(string name)
    {
        lock (Gate) return Load().ContainsKey(name.Trim());
    }

    /// <summary>金鑰的值；沒有或解不開 = null。</summary>
    public static string? Get(string name)
    {
        string? protectedValue;
        lock (Gate)
            if (!Load().TryGetValue(name.Trim(), out protectedValue)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            Log.Warn($"金鑰「{name}」解不開（可能是在別台電腦或別的帳號存的）：{ex.Message}");
            return null;
        }
    }

    public static void Set(string name, string value)
    {
        var data = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
        lock (Gate)
        {
            var all = Load();
            all[name.Trim()] = data;
            Save(all);
        }
    }

    public static void Remove(string name)
    {
        lock (Gate)
        {
            var all = Load();
            if (all.Remove(name.Trim())) Save(all);
        }
    }

    private static Dictionary<string, string> Load()
    {
        if (_cache != null) return _cache;
        try
        {
            if (File.Exists(FilePath))
                _cache = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn("讀不到金鑰檔：" + ex.Message);
        }
        _cache = new Dictionary<string, string>(_cache ?? new(), StringComparer.OrdinalIgnoreCase);
        return _cache;
    }

    private static void Save(Dictionary<string, string> all)
    {
        Directory.CreateDirectory(AppPaths.LocalData);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, FilePath, true);
        _cache = all;
    }
}
