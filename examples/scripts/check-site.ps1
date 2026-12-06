# check-site.ps1：檢查網站有沒有正常運作（給 DesktopPet 的流程用，說明在 docs/FLOWS.md）
#
#   -Mode local （預設）：本機的網站 + ngrok 有沒有在跑、通道還在不在。
#                         只問自己的電腦，不經過 ngrok，不算 ngrok 的流量，可以每分鐘跑。
#   -Mode public        ：從外面連 -Public 的網址，確認別人真的連得到。
#                         用 ngrok 免費方案時每次都算請求數，建議 15 分鐘一次。
#
# 例子：
#   check-site.ps1 -Local http://localhost:5173/ -Public https://你的網址.ngrok-free.app/
#   check-site.ps1 -Mode public -Public https://你的網址.ngrok-free.app/
#
# 正常：印出「正常」，結束代碼 0。有問題：最後一行寫原因，結束代碼 1（寵物頭上會顯示這一行）。

param(
    [ValidateSet('local', 'public')]
    [string]$Mode = 'local',
    [string]$Local = 'http://localhost:5173/',
    # 對外的網址；local 模式沒給的話，只確認 ngrok 有任何一個通道
    [string]$Public = '',
    # 不用 ngrok 的話設成空的：local 模式只檢查本機的網站
    [string]$NgrokApi = 'http://127.0.0.1:4040/api/tunnels'
)

[Console]::OutputEncoding = [Text.Encoding]::UTF8
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ErrorActionPreference = 'Stop'

function Fail([string]$message) {
    Write-Output $message
    exit 1
}

function Why($err) {
    $response = $err.Exception.Response
    if ($response -and $response.StatusCode) { return "HTTP $([int]$response.StatusCode) $($response.StatusCode)" }
    return $err.Exception.Message
}

if ($Mode -eq 'local') {
    # 1. 本機的網站
    try { $null = Invoke-WebRequest $Local -UseBasicParsing -TimeoutSec 10 }
    catch { Fail "本機的網站沒有回應（$Local）：$(Why $_)" }

    # 2. ngrok 有沒有在跑、通道還在不在（問 ngrok 自己的 4040）
    if ($NgrokApi) {
        try { $tunnels = @((Invoke-RestMethod $NgrokApi -TimeoutSec 5).tunnels) }
        catch { Fail "ngrok 沒有在跑（$NgrokApi 沒有回應）" }

        if ($Public) {
            $want = $Public.TrimEnd('/')
            if (-not ($tunnels | Where-Object { $_.public_url.TrimEnd('/') -eq $want })) {
                Fail "ngrok 開著，但沒有 $want 這個通道"
            }
        }
        elseif ($tunnels.Count -eq 0) {
            Fail "ngrok 開著，但沒有任何通道"
        }
    }
    Write-Output "正常"
    exit 0
}

# 3. 從外面連得到
if (-not $Public) { Fail "請用 -Public 指定對外的網址" }
try {
    $null = Invoke-WebRequest $Public -UseBasicParsing -TimeoutSec 20 -Headers @{ 'ngrok-skip-browser-warning' = '1' }
}
catch { Fail "外面連不到 $Public：$(Why $_)" }
Write-Output "正常"
exit 0
