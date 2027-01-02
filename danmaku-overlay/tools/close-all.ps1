# 一键关闭弹幕叠加的所有服务（兜底脚本）
# 优先走服务端接口让它正常退出；接口连不上（比如服务卡死）时再按命令行特征强杀。
# 只匹配带本项目调试端口 + 项目路径的浏览器，不碰用户自己开的 Edge。
$ErrorActionPreference = 'SilentlyContinue'

try {
  Invoke-WebRequest -Uri 'http://127.0.0.1:8787/api/shutdown-all' -Method Post -TimeoutSec 3 -UseBasicParsing | Out-Null
  Start-Sleep -Milliseconds 2200
} catch {}

# 控制中心 WebView2 微型壳：按进程名结束（本机只有本项目用 control-center.exe 这个名字），排除当前进程自身
$ccProcs = @(Get-Process -Name 'control-center' -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $PID })
foreach ($p in $ccProcs) {
  taskkill /PID $p.Id /T /F | Out-Null
}
if ($ccProcs.Count -gt 0) {
  Write-Host "已关闭控制中心窗口（$($ccProcs.Count) 个进程）"
}

function Stop-ByMarker([string]$marker, [string]$nameFilter, [string]$label) {
  $procs = @(Get-CimInstance Win32_Process -Filter $nameFilter |
    Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -and $_.CommandLine.Contains($marker) })
  foreach ($p in $procs) {
    taskkill /PID $p.ProcessId /T /F | Out-Null
  }
  if ($procs.Count -gt 0) {
    Write-Host "已关闭$label（$($procs.Count) 个进程）"
  }
}

$browsers = @(Get-CimInstance Win32_Process -Filter "Name='msedge.exe' OR Name='chrome.exe'" |
  Where-Object {
    $_.ProcessId -ne $PID -and $_.CommandLine -and
    $_.CommandLine.Contains('--remote-debugging-port=') -and
    $_.CommandLine.Contains('danmaku-overlay')
  })
foreach ($p in $browsers) {
  taskkill /PID $p.ProcessId /T /F | Out-Null
}
if ($browsers.Count -gt 0) {
  Write-Host "已关闭抓弹幕浏览器（$($browsers.Count) 个进程）"
}

# 原生 exe 弹幕窗：只认进程名 danmaku-overlay.exe 且命令行里带这个 exe 名的进程（即本项目拉起的弹幕层）
Stop-ByMarker 'danmaku-overlay.exe' "Name='danmaku-overlay.exe'" '弹幕窗（原生 exe）'

$conns = @(Get-NetTCPConnection -State Listen -LocalPort 8787 -ErrorAction SilentlyContinue)
if ($conns.Count -gt 0) {
  foreach ($procId in ($conns.OwningProcess | Select-Object -Unique)) {
    if ($procId -ne $PID) {
      taskkill /PID $procId /T /F | Out-Null
    }
  }
  Write-Host '已关闭控制端服务'
}

Write-Host '完成。'
