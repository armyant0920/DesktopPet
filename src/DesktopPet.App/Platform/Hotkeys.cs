using static DesktopPet.App.Platform.Native;

namespace DesktopPet.App.Platform;

/// <summary>全域快捷鍵（例如 "Ctrl+Alt+H"）。</summary>
internal sealed class Hotkeys : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly Dictionary<int, Action> _actions = new();
    private int _nextId = 1;

    public Hotkeys(IntPtr hwnd) => _hwnd = hwnd;

    /// <summary>註冊成功回傳 true；格式錯誤或被其他程式佔用回傳 false。</summary>
    public bool Register(string? spec, Action action)
    {
        if (string.IsNullOrWhiteSpace(spec) || !TryParse(spec, out int mods, out int vk)) return false;
        int id = _nextId++;
        if (!RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk)) return false;
        _actions[id] = action;
        return true;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_hwnd, id);
        _actions.Clear();
    }

    public bool Handle(int id)
    {
        if (!_actions.TryGetValue(id, out var a)) return false;
        a();
        return true;
    }

    public static bool TryParse(string spec, out int mods, out int vk)
    {
        mods = 0;
        vk = 0;
        foreach (var raw in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= MOD_CONTROL; break;
                case "alt": mods |= MOD_ALT; break;
                case "shift": mods |= MOD_SHIFT; break;
                case "win" or "windows": mods |= MOD_WIN; break;
                default:
                    if (vk != 0) return false;
                    if (raw.Length == 1 && char.IsLetterOrDigit(raw[0])) vk = char.ToUpperInvariant(raw[0]);
                    else if (Enum.TryParse<Keys>(raw, true, out var k)) vk = (int)k;
                    else return false;
                    break;
            }
        }
        return vk != 0 && mods != 0;
    }

    public void Dispose() => UnregisterAll();
}
