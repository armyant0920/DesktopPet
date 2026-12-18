using DesktopPet.App.Platform;

namespace DesktopPet.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // DesktopPet.exe signal …：Claude Code 的 hook、其他程式回報工作狀態。送完就結束，不開視窗。
        // 這種行程是 Claude Code 每個 hook 都會開一個的，絕對不能留在背景（會累積、鎖住 DesktopPet.exe）。
        if (args.Length > 0 && args[0] == "signal")
        {
            ExitGuard.Arm(TimeSpan.FromSeconds(15), "signal");
            return SignalClient.Run(args);
        }

        // 同一個使用者只跑一份；重複啟動時改成「把寵物叫出來」
        using var mutex = new Mutex(true, @"Local\DesktopPet.SingleInstance", out bool first);
        if (!first)
        {
            MessageWindow.SignalExistingInstance();
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("未處理的例外（UI）", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("未處理的例外", e.ExceptionObject as Exception);

        try
        {
            using var app = new PetApp();
            Application.Run(app);
            // 訊息迴圈結束了：萬一收拾時卡住、或還有什麼讓行程留著（例如外部元件的前景執行緒），最多再等幾秒
            ExitGuard.Arm(TimeSpan.FromSeconds(10), "結束");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("啟動失敗", ex);
            MessageBox.Show("DesktopPet 發生錯誤，詳細內容在記錄檔：\n" + Log.FilePath + "\n\n" + ex.Message,
                "DesktopPet", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
