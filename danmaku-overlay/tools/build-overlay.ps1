<#
  build-overlay.ps1 —— 构建弹幕窗原生 exe：app\Overlay\Overlay.csproj → bin\danmaku-overlay.exe

  用法（任意目录）：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-overlay.ps1

  做的事：
    1. 找带 SDK 的 dotnet：先 PATH 里的 dotnet，再 %USERPROFILE%\.dotnet\dotnet.exe（本机 SDK 装在用户目录），
       最后试 %DOTNET_ROOT%\dotnet.exe 和 %ProgramFiles%\dotnet\dotnet.exe；只认 --list-sdks 有输出的。
    2. dotnet build app\Overlay\Overlay.csproj -c Release
    3. 把生成的 danmaku-overlay.exe 覆盖复制到 项目根\bin\danmaku-overlay.exe，打印路径和大小。

  不写死任何机器上的绝对路径：项目根 = 本脚本所在目录（tools）的上一级。
#>
$ErrorActionPreference = 'Stop'

$root   = Split-Path -Parent $PSScriptRoot
$proj   = Join-Path $root 'app\Overlay\Overlay.csproj'
$relDir = Join-Path $root 'app\Overlay\bin\Release'
$outDir = Join-Path $root 'bin'
$outExe = Join-Path $outDir 'danmaku-overlay.exe'

function Get-DotnetCandidates {
  $list = New-Object System.Collections.ArrayList
  $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
  if ($cmd -and $cmd.Source) { [void]$list.Add($cmd.Source) }
  if ($env:USERPROFILE) { [void]$list.Add((Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')) }
  if ($env:DOTNET_ROOT) { [void]$list.Add((Join-Path $env:DOTNET_ROOT 'dotnet.exe')) }
  if ($env:ProgramFiles) { [void]$list.Add((Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')) }
  # 去重（不区分大小写）
  $seen = New-Object System.Collections.ArrayList
  $uniq = New-Object System.Collections.ArrayList
  foreach ($p in $list) {
    if (-not $p) { continue }
    $key = $p.ToLowerInvariant()
    if ($seen -notcontains $key) { [void]$seen.Add($key); [void]$uniq.Add($p) }
  }
  return $uniq
}

function Get-SdkList([string]$exe) {
  try {
    if (-not (Test-Path -LiteralPath $exe)) { return @() }
    $out = & $exe --list-sdks 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $out) { return @() }
    return @($out)
  } catch {
    return @()
  }
}

try {
  if (-not (Test-Path -LiteralPath $proj)) { throw "找不到工程文件：$proj" }

  $dotnet = $null
  $tried = New-Object System.Collections.ArrayList
  foreach ($c in (Get-DotnetCandidates)) {
    $sdks = @(Get-SdkList $c)
    if ($sdks.Count -gt 0) { $dotnet = $c; $sdkLine = $sdks[0]; break }
    [void]$tried.Add($c)
  }
  if (-not $dotnet) {
    $detail = if ($tried.Count -gt 0) { "（已检查：$($tried -join '；')，都没有可用的 .NET SDK）" } else { '' }
    throw "找不到带 SDK 的 dotnet$detail。请安装 .NET 8 SDK（可装到 `$env:USERPROFILE\.dotnet 或加入 PATH）后重试。"
  }

  Write-Host "项目根 : $root"
  Write-Host "dotnet : $dotnet  ($($sdkLine -replace '\s+\[.*$',''))"
  Write-Host "工程   : $proj"

  $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
  $env:DOTNET_NOLOGO = '1'
  & $dotnet build $proj -c Release
  if ($LASTEXITCODE -ne 0) { throw "构建失败：dotnet build 退出码 $LASTEXITCODE" }

  $built = Get-ChildItem -LiteralPath $relDir -Filter 'danmaku-overlay.exe' -Recurse -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if (-not $built) { throw "构建命令成功了，但在 $relDir 下没找到 danmaku-overlay.exe" }

  if (-not (Test-Path -LiteralPath $outDir)) { [void](New-Item -ItemType Directory -Path $outDir -Force) }
  Copy-Item -LiteralPath $built.FullName -Destination $outExe -Force

  $item = Get-Item -LiteralPath $outExe
  Write-Host ("构建成功：{0}（{1:N0} 字节，{2:N1} KB）" -f $outExe, $item.Length, ($item.Length / 1KB))
  exit 0
} catch {
  Write-Host ("构建失败：{0}" -f $_.Exception.Message) -ForegroundColor Red
  exit 1
}
