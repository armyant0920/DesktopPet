using DesktopPet.Core.Features.Flows;

namespace DesktopPet.Core.Features;

/// <summary>保持電腦醒著：什麼時候不讓 Windows 閒置一段時間就自己睡著。</summary>
public enum KeepAwakeMode
{
    /// <summary>不管，照 Windows 的電源設定。</summary>
    Off,
    /// <summary>有會自己開始的流程（定時、盯資料夾），或流程正在跑時。</summary>
    Flows,
    /// <summary>DesktopPet 開著就一直保持（給內網穿透、排程主機…不是流程的東西）。</summary>
    Always,
}

/// <summary>判斷這一刻要不要保持醒著用到的東西。</summary>
public sealed record KeepAwakeInput
{
    public KeepAwakeMode Mode { get; init; } = KeepAwakeMode.Flows;
    /// <summary>暫時保持到這個時間：不管模式、用不用電池都保持。</summary>
    public DateTime? Until { get; init; }
    /// <summary>螢幕也不要關。</summary>
    public bool Display { get; init; }
    /// <summary>用電池時也保持（關著 = 拔掉電源就照 Windows 的設定）。</summary>
    public bool OnBatteryToo { get; init; }
    /// <summary>現在用電池。</summary>
    public bool OnBattery { get; init; }
    /// <summary>會自己開始的流程有幾個（<see cref="KeepAwake.NeedsMachine"/>）。</summary>
    public int Waiting { get; init; }
    /// <summary>正在跑的流程有幾個。</summary>
    public int Running { get; init; }
}

/// <summary>結果：要不要保持、螢幕要不要也亮著、為什麼（給選單、記錄、powercfg /requests 看）。</summary>
public readonly record struct KeepAwakeDecision(bool Awake, bool Display, string Why);

/// <summary>保持電腦醒著的判斷（純函式；App 拿結果跟 Windows 要求「先不要睡」）。</summary>
public static class KeepAwake
{
    public static KeepAwakeMode Parse(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "off" or "no" or "false" => KeepAwakeMode.Off,
        "always" or "on" or "true" => KeepAwakeMode.Always,
        _ => KeepAwakeMode.Flows,
    };

    public static string Name(KeepAwakeMode m) => m switch
    {
        KeepAwakeMode.Off => "off",
        KeepAwakeMode.Always => "always",
        _ => "flows",
    };

    /// <summary>
    /// 這個流程需要電腦醒著等它：啟用、會自己開始（定時、盯資料夾），而且不是已經做完的一次性流程。
    /// 接在別的流程後面的不用算（前面那個會算）；手動、拖檔案、DesktopPet 開啟時的不會在你離開時自己開始。
    /// </summary>
    public static bool NeedsMachine(FlowDefinition f, FlowState? state) =>
        f.Enabled
        && f.Trigger.Kind is FlowTriggerKind.Schedule or FlowTriggerKind.Folder
        && !(f.Once && state?.Finished == true);

    public static KeepAwakeDecision Decide(KeepAwakeInput i, DateTime now)
    {
        if (i.Until is { } until && until > now)
            return new(true, i.Display, $"暫時保持到 {When(until, now)}");
        if (i.Mode == KeepAwakeMode.Off)
            return new(false, false, "照 Windows 的設定");
        if (i.OnBattery && !i.OnBatteryToo)
            return new(false, false, "用電池中，照 Windows 的設定");
        if (i.Mode == KeepAwakeMode.Always)
            return new(true, i.Display, "一直保持");
        // 先說等著的流程：流程開始、結束時原因才不會一直換
        if (i.Waiting > 0)
            return new(true, i.Display, $"有 {i.Waiting} 個定時或盯資料夾的流程");
        if (i.Running > 0)
            return new(true, i.Display, "流程正在跑");
        return new(false, false, "沒有定時或盯資料夾的流程，照 Windows 的設定");
    }

    /// <summary>下一個早上 <paramref name="hour"/> 點（還沒到就是今天，過了就是明天）。</summary>
    public static DateTime NextMorning(DateTime now, int hour = 9) =>
        now.Hour < hour ? now.Date.AddHours(hour) : now.Date.AddDays(1).AddHours(hour);

    /// <summary>「18:30」「明天 09:00」「12/24 09:00」。</summary>
    public static string When(DateTime t, DateTime now) =>
        t.Date == now.Date ? t.ToString("HH:mm")
        : t.Date == now.Date.AddDays(1) ? "明天 " + t.ToString("HH:mm")
        : t.ToString("M/d HH:mm");
}
