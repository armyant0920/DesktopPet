using System.Globalization;

namespace DesktopPet.Core.Features.Memory;

/// <summary>
/// 一個行程這一刻的樣子（App 從 Windows 讀出來；測試自己造）。
/// </summary>
public sealed record ProcessSample
{
    public int Pid { get; init; }
    /// <summary>行程名稱（不含 .exe，例如 <c>chrome</c>、<c>svchost</c>、<c>Memory Compression</c>）。</summary>
    public string Name { get; init; } = "";
    /// <summary>執行檔的完整路徑；讀不到（沒有權限、系統行程）= null。</summary>
    public string? Path { get; init; }
    /// <summary>執行檔裡的「檔案描述」（例如 <c>Google Chrome</c>）；沒有 = null。</summary>
    public string? Description { get; init; }
    /// <summary>用掉的記憶體（位元組）：私人工作集，讀不到時是一般的工作集（<see cref="Exact"/> = false）。</summary>
    public long Bytes { get; init; }
    /// <summary>是私人工作集（和工作管理員「詳細資料」的「記憶體」欄同一個數字）。</summary>
    public bool Exact { get; init; } = true;
    /// <summary>和 DesktopPet 同一個使用者、同一個登入階段。讀不到 = false（當作別人的，不能結束）。</summary>
    public bool Mine { get; init; }
    /// <summary>Windows 標成「關鍵」的行程（結束會讓電腦當掉）。</summary>
    public bool Critical { get; init; }
    /// <summary>開始的時間（FILETIME；0 = 不知道）：結束之前用來確認 pid 沒有被別的行程重複使用。</summary>
    public long Started { get; init; }
    /// <summary>看得到的視窗有幾個（可以「好好關」的對象）。</summary>
    public int Windows { get; init; }
    /// <summary>第一個視窗的標題（給你認是哪一個）。</summary>
    public string? WindowTitle { get; init; }
    /// <summary>上層行程（誰啟動了它；0 = 不知道）。</summary>
    public int ParentPid { get; init; }
    /// <summary>命令列（讀不到 = null）。</summary>
    public string? CommandLine { get; init; }
    /// <summary>在聽的連接埠（TCP 等待連線、UDP 綁定）。</summary>
    public IReadOnlyList<PortUse> Ports { get; init; } = Array.Empty<PortUse>();
}

/// <summary>一個行程在用的連接埠：<c>TCP 0.0.0.0:5000</c>。</summary>
public sealed record PortUse(string Protocol, int Port, string Address)
{
    public override string ToString() => $"{Protocol} {(Address.Contains(':') ? $"[{Address}]" : Address)}:{Port}";
}

/// <summary>Windows 回報的記憶體總量（位元組）。</summary>
public readonly record struct MemoryStatus(long Total, long Available, long PageFileUsed = 0)
{
    public long Used => Math.Max(0, Total - Available);
    /// <summary>用了幾 %（0～100）。</summary>
    public double Percent => Total <= 0 ? 0 : Math.Clamp(Used * 100.0 / Total, 0, 100);
}

/// <summary>數字給人看的樣子。</summary>
public static class MemoryText
{
    /// <summary>「11.7 GB」「632 MB」「85 KB」。</summary>
    public static string Size(long bytes)
    {
        const double K = 1024, M = K * 1024, G = M * 1024;
        var c = CultureInfo.InvariantCulture;
        double b = Math.Max(0, bytes);
        if (b >= G) return (b / G).ToString(b >= 100 * G ? "0" : "0.0", c) + " GB";
        if (b >= M) return (b / M).ToString("0", c) + " MB";
        return (b / K).ToString("0", c) + " KB";
    }

    /// <summary>「78%」。</summary>
    public static string Percent(double p) => Math.Round(p).ToString("0", CultureInfo.InvariantCulture) + "%";
}
