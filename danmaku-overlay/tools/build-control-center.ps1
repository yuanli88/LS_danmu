<#
  build-control-center.ps1 —— 构建控制中心 WebView2 微型壳：app\ControlCenter\ControlCenter.csproj → bin\control-center.exe

  用法（任意目录）：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-control-center.ps1

  做的事：
    1. 找带 SDK 的 dotnet：先 PATH 里的 dotnet，再 %USERPROFILE%\.dotnet\dotnet.exe（本机 SDK 装在用户目录），
       最后试 %DOTNET_ROOT%\dotnet.exe 和 %ProgramFiles%\dotnet\dotnet.exe；只认 --list-sdks 有输出的。
    2. dotnet build app\ControlCenter\ControlCenter.csproj -c Release
       （Microsoft.Web.WebView2 首次需要联网 restore，包会进用户 NuGet 缓存）
    3. 把生成的 control-center.exe 及运行所需 DLL（WebView2 托管库 + 原生 WebView2Loader.dll）
       覆盖复制到 项目根\bin\，打印每个文件大小与合计。

  不写死任何机器上的绝对路径：项目根 = 本脚本所在目录（tools）的上一级。
#>
$ErrorActionPreference = 'Stop'

$root   = Split-Path -Parent $PSScriptRoot
$proj   = Join-Path $root 'app\ControlCenter\ControlCenter.csproj'
$relDir = Join-Path $root 'app\ControlCenter\bin\Release'
$outDir = Join-Path $root 'bin'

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

  # 输出目录里找 exe（SDK 风格工程会在 bin\Release\net48 之类子目录里）
  $built = Get-ChildItem -LiteralPath $relDir -Filter 'control-center.exe' -Recurse -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if (-not $built) { throw "构建命令成功了，但在 $relDir 下没找到 control-center.exe" }
  $builtDir = $built.DirectoryName

  if (-not (Test-Path -LiteralPath $outDir)) { [void](New-Item -ItemType Directory -Path $outDir -Force) }

  # 复制 exe + 运行所需 DLL（WebView2 托管封装、WebView2Loader.dll 等；不含 pdb / xml / 未用到的 Wpf 封装）
  $files = @(Get-ChildItem -LiteralPath $builtDir -File | Where-Object {
    ($_.Extension -eq '.exe' -or $_.Extension -eq '.dll') -and $_.Name -ne 'Microsoft.Web.WebView2.Wpf.dll'
  })
  if (-not ($files | Where-Object { $_.Name -eq 'control-center.exe' })) { throw "构建输出目录里没有 control-center.exe：$builtDir" }
  if (-not ($files | Where-Object { $_.Name -eq 'WebView2Loader.dll' })) { throw "构建输出目录里缺少 WebView2Loader.dll：$builtDir" }

  $total = 0
  foreach ($f in $files) {
    Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $outDir $f.Name) -Force
    $item = Get-Item -LiteralPath (Join-Path $outDir $f.Name)
    $total += $item.Length
    Write-Host ("  {0,-36} {1,10:N0} 字节  {2,8:N1} KB" -f $item.Name, $item.Length, ($item.Length / 1KB))
  }

  Write-Host ("构建成功：{0} 个文件，合计 {1:N0} 字节（{2:N2} MB）→ {3}" -f $files.Count, $total, ($total / 1MB), $outDir)
  exit 0
} catch {
  Write-Host ("构建失败：{0}" -f $_.Exception.Message) -ForegroundColor Red
  exit 1
}
