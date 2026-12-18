using System.Diagnostics;

namespace DesktopPet.App.Platform;

/// <summary>
/// 保證程序真的會結束：開始結束之後，過了期限還沒結束就直接結束自己的行程。
/// <para>
/// 有些東西會讓行程卡住、留在背景（某個 Dispose 卡住、外部元件留下前景執行緒…）。
/// 卡住的行程看不到、卻會鎖住 DesktopPet.exe（建置時無法覆蓋），所以結束時一定要有最後一道保險。
/// </para>
/// 只用在「已經決定要結束」之後；設定、紀錄在這之前就該存好。
/// </summary>
internal static class ExitGuard
{
    private static int _armed;

    /// <summary>從現在起 <paramref name="limit"/> 之內沒結束，就強制結束這個行程（只有第一次呼叫算數）。</summary>
    public static void Arm(TimeSpan limit, string what)
    {
        if (Interlocked.Exchange(ref _armed, 1) != 0) return;
        var thread = new Thread(() =>
        {
            Thread.Sleep(limit);
            try { Log.Warn($"{what}：{limit.TotalSeconds:0} 秒內沒有結束，強制結束行程"); } catch { }
            try { Process.GetCurrentProcess().Kill(); }
            catch { Environment.FailFast($"DesktopPet {what}：沒辦法結束"); }
        })
        {
            IsBackground = true, // 行程正常結束時不必等它
            Name = "DesktopPet 結束保險",
        };
        thread.Start();
    }
}
