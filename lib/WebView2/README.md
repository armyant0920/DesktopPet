# WebView2 SDK（內附）

系統匣控制面板（`src/DesktopPet.App/UI/ControlPanel.cs`）用 WebView2 顯示 HTML。
這裡放的是 NuGet 套件 **Microsoft.Web.WebView2 1.0.4370.26** 裡我們用到的檔案，讓專案不用連到 nuget.org 也能建置（公司電腦的 NuGet 來源常常只有內部的）。

| 檔案 | 套件裡的位置 | 用途 |
|---|---|---|
| `Microsoft.Web.WebView2.Core.dll` | `lib_manual/netcoreapp3.0/` | WebView2 的 .NET 介面 |
| `Microsoft.Web.WebView2.WinForms.dll` | `lib_manual/netcoreapp3.0/` | WinForms 的 `WebView2` 控制項 |
| `runtimes/win-x64/WebView2Loader.dll` 等 | `runtimes/win-*/native/` | 找到並啟動電腦上的 WebView2 執行階段 |
| `LICENSE.txt`、`NOTICE.txt` | 套件根目錄 | 授權（BSD 風格，可以再散布，要附上授權文字） |

- 瀏覽器本體（WebView2 Runtime）不在這裡：Windows 10／11 已經內建，由 Windows Update 更新。
- 建置時這些檔案會複製到輸出資料夾（`runtimes\win-*\` 裡的 Loader 依執行的架構挑一個，見 `ControlPanel.LoaderFolder`）。

## 更新版本

1. 從 https://www.nuget.org/packages/Microsoft.Web.WebView2 下載新的 `.nupkg`（它是 zip 檔）。
2. 把上表的檔案換掉，更新這份說明與 `DesktopPet.App.csproj` 註解裡的版本號。
3. 建置、在 Windows 上打開控制面板確認。
