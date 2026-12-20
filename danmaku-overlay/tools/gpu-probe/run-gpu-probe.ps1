<#
  GPU overlay probe (P2): compiles app\GpuOverlay.cs and runs the GPU danmaku
  engine for a bounded time, isolated from the production runtime directory.

  Usage (from anywhere):
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\gpu-probe\run-gpu-probe.ps1 -Demo -Stats -Seconds 9
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\gpu-probe\run-gpu-probe.ps1 -Demo -Stats -DemoInterval 150 -Seconds 8
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\gpu-probe\run-gpu-probe.ps1 -Feed C:\temp\probe\danmaku.jsonl -Stats -Seconds 9
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\gpu-probe\run-gpu-probe.ps1 -Demo -Stats -HotCfg -Seconds 9 -ShotPath C:\temp\gpu-p2.png
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\gpu-probe\run-gpu-probe.ps1 -Feed C:\temp\probe\danmaku.jsonl -Seconds 19
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\gpu-probe\run-gpu-probe.ps1 -Demo -Stats -Adapter discrete -Seconds 9
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\gpu-probe\run-gpu-probe.ps1 -Demo -Stats -Adapter integrated -Seconds 9

  -Adapter auto|discrete|integrated (default auto):
    - auto: keep the system default adapter order (same as before)
    - discrete / integrated: ask DXGI (IDXGIFactory6::EnumAdapterByGpuPreference)
      for the high-performance / minimum-power hardware adapter and create the
      D3D11 device explicitly on it; if any GPU init step fails, the engine
      falls back to auto once, then WARP, then exit 10 (DIB fallback)
    - the chosen adapter and mode are printed in the [gpu] log and reported in
      overlay-stats.json as "adapter" / "adapterMode"

  What it does:
    - compiles app\GpuOverlay.cs with Add-Type (PS 5.1, C# 5, pure ASCII source,
      -ReferencedAssemblies 'System.Drawing' like the production launcher)
    - prepares an ISOLATED runtime dir (default: %TEMP%\danmaku-gpu-probe-<pid>)
      holding overlay-config.json, overlay-stats.json and (non-demo) danmaku.jsonl.
      It refuses any path inside <project root>\runtime (production).
    - arms a watchdog that posts WM_CLOSE to the "danmaku-gpu" window after
      -Seconds seconds (and force-exits the probe process as a last resort)
    - non-demo mode: optionally pre-writes -Prewrite history lines (must be
      skipped by the feed prime), then appends -FeedLines live lines starting at
      +FeedDelayMs every FeedIntervalMs (real feed path, JSONL with "t" field)
    - -HotCfg: rewrites overlay-config.json once at +HotDelayMs with a new
      opacity / laneGap / queuePolicy to exercise config hot reload
    - -ShotPath: saves a PNG screenshot of the primary screen at ~45% of the run
    - prints the overlay's [gpu] / -Stats stdout, the final stats JSON, a field
      completeness check, a renderer=gpu check and a leftover-window check
    - exits with the code returned by [GpuOverlay]::Run (0 ok, 10 init failed,
      2 EndDraw, 3 Present, 4 DComp Commit)
#>
param(
  [int]$Seconds = 10,
  [int]$FontSize = 30,
  [double]$Speed = 180,
  [int]$MaxItems = 0,
  [double]$Opacity = 0.95,
  [int]$Margin = 48,
  [ValidateSet('full', 'half', 'quarter')][string]$Region = 'full',
  # GPU adapter preference passed to [GpuOverlay]::Run (-Adapter)
  [ValidateSet('auto', 'discrete', 'integrated')][string]$Adapter = 'auto',
  [switch]$Demo,
  [int]$DemoInterval = 900,
  [switch]$Stats,
  # Optional feed file (non-demo mode). Default: <RuntimeDir>\danmaku.jsonl
  [string]$Feed = '',
  # Optional isolated runtime dir. Default: %TEMP%\danmaku-gpu-probe-<pid>
  [string]$RuntimeDir = '',
  # Non-demo feed scenario: history lines written BEFORE start (must be skipped)
  [int]$Prewrite = 0,
  # Non-demo feed scenario: live lines appended AFTER start
  [int]$FeedLines = 5,
  [int]$FeedDelayMs = 1500,
  [int]$FeedIntervalMs = 350,
  # Optional config hot-reload scenario
  [switch]$HotCfg,
  [double]$HotOpacity = 0.35,
  [string]$HotPolicy = 'drop',
  [int]$HotLaneGap = 200,
  [int]$HotDelayMs = 3500,
  # Optional screenshot self-check
  [string]$ShotPath = '',
  [int]$ShotDelayMs = 0,
  # Self-test: force GPU init failure (expect exit code 10, no stats, no leftover window)
  [switch]$SelfTestInitFail,
  # Self-test: force the explicit adapter (discrete/integrated) path to fail;
  # expect a fallback to the system default adapter (auto) and a normal run
  [switch]$SelfTestAdapterFail,
  # Self-test: skip the compositor clock and exercise the 90fps timer fallback
  [switch]$ForceTimerPace,
  # Self-test: post WM_HOTKEY (id 1) to the overlay window after N ms (0 = off);
  # exercises the Ctrl+Alt+D exit path even when RegisterHotKey is taken
  [int]$SelfTestHotkeyMs = 0
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cs = Join-Path $root 'app\GpuOverlay.cs'

Write-Host ("[probe] ps=" + $PSVersionTable.PSVersion.ToString() + " 64bit=" + ([IntPtr]::Size -eq 8) + " root=" + $root)
if (-not (Test-Path -LiteralPath $cs)) {
  Write-Host ("[probe] missing source: " + $cs)
  exit 1
}

Write-Host ("[probe] Add-Type " + $cs + " -ReferencedAssemblies System.Drawing")
try {
  Add-Type -Path $cs -ReferencedAssemblies 'System.Drawing'
} catch {
  Write-Host "[probe] COMPILE FAILED"
  Write-Host ("[probe] " + $_.Exception.Message)
  if ($_.Exception.InnerException) {
    Write-Host ("[probe] inner: " + $_.Exception.InnerException.Message)
  }
  exit 1
}
Write-Host "[probe] compile OK"

# ---------------------------------------------------------------------------
# Isolated runtime directory (never the production runtime\ dir)
# ---------------------------------------------------------------------------
$inv = [Globalization.CultureInfo]::InvariantCulture
$prodRuntime = [IO.Path]::GetFullPath((Join-Path $root 'runtime')).TrimEnd('\')

if ([string]::IsNullOrWhiteSpace($RuntimeDir)) {
  $RuntimeDir = Join-Path $env:TEMP ("danmaku-gpu-probe-" + $PID)
}
$rtFull = [IO.Path]::GetFullPath($RuntimeDir).TrimEnd('\')
if ($rtFull -ieq $prodRuntime -or $rtFull.StartsWith($prodRuntime + '\', [StringComparison]::OrdinalIgnoreCase)) {
  Write-Host ("[probe] REFUSING runtime dir inside production runtime: " + $rtFull)
  exit 1
}
if (-not (Test-Path -LiteralPath $rtFull)) {
  New-Item -ItemType Directory -Path $rtFull -Force | Out-Null
}

if ([string]::IsNullOrWhiteSpace($Feed)) {
  $feedPath = Join-Path $rtFull 'danmaku.jsonl'
} else {
  $feedPath = [IO.Path]::GetFullPath($Feed)
  if ($feedPath -ieq $prodRuntime -or $feedPath.StartsWith($prodRuntime + '\', [StringComparison]::OrdinalIgnoreCase)) {
    Write-Host ("[probe] REFUSING feed path inside production runtime: " + $feedPath)
    exit 1
  }
}
$statsPath = Join-Path $rtFull 'overlay-stats.json'
$cfgPath = Join-Path $rtFull 'overlay-config.json'
$utf8 = New-Object System.Text.UTF8Encoding($false)

$speedStr = ([double]$Speed).ToString('0.0##', $inv)
$opacityStr = ([double]$Opacity).ToString('0.0##', $inv)
$cfgJson = '{"region":"' + $Region + '","fontSize":' + $FontSize + ',"opacity":' + $opacityStr + ',"speed":' + $speedStr + ',"laneGap":48,"queuePolicy":"queue"}'
[IO.File]::WriteAllText($cfgPath, $cfgJson, $utf8)

Write-Host ("[probe] runtimeDir=" + $rtFull)
Write-Host ("[probe] feed=" + $feedPath + "  stats=" + $statsPath + "  cfg=" + $cfgPath)
Write-Host ("[probe] initial cfg=" + $cfgJson)
Write-Host ("[probe] args: seconds=" + $Seconds + " demo=" + [bool]$Demo + " demoInterval=" + $DemoInterval + " stats=" + [bool]$Stats + " region=" + $Region + " fontSize=" + $FontSize + " speed=" + $Speed + " opacity=" + $Opacity + " margin=" + $Margin + " maxItems=" + $MaxItems + " adapter=" + $Adapter)

if (-not $Demo) {
  if ($Prewrite -gt 0) {
    $sb = New-Object System.Text.StringBuilder
    for ($i = 1; $i -le $Prewrite; $i++) {
      [void]$sb.Append('{"id":' + $i + ',"ts":0,"u":"hist","t":"history-' + $i + '","k":"chat"}' + "`n")
    }
    [IO.File]::WriteAllText($feedPath, $sb.ToString(), $utf8)
    Write-Host ("[probe] prewrote " + $Prewrite + " history lines to feed (prime must skip them)")
  } elseif (-not (Test-Path -LiteralPath $feedPath)) {
    [IO.File]::WriteAllText($feedPath, '', $utf8)
  }
} else {
  Write-Host "[probe] demo mode: feed file is not read by the overlay"
}

# ---------------------------------------------------------------------------
# C# helper: watchdog / feed append / config rewrite / screenshot
# ---------------------------------------------------------------------------
$ctlSrc = @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class GpuProbeCtl
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int n);

    // The probe runs GpuOverlay.Run in-process, so its overlay window belongs
    // to THIS process. Matching by title alone (FindWindowW) can hit the
    // production overlay of another process and close it (watchdog) - always
    // scope overlay lookups to the current PID.
    static IntPtr FindOwnOverlay()
    {
        uint self = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == self) {
                StringBuilder sb = new StringBuilder(64);
                GetWindowTextW(h, sb, 64);
                if (sb.ToString() == "danmaku-gpu") { found = h; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static IntPtr FindOverlay()
    {
        return FindOwnOverlay();
    }

    // After timeoutMs post WM_CLOSE to this process' overlay window; if it is
    // still alive after graceMs more, terminate this probe process so it can
    // never hang (never touches overlay windows of other processes).
    public static void Watchdog(int timeoutMs, int graceMs)
    {
        Thread t = new Thread(delegate() {
            try {
                Thread.Sleep(Math.Max(1, timeoutMs));
                IntPtr h = FindOwnOverlay();
                if (h != IntPtr.Zero) {
                    Console.WriteLine("[probe-wd] posting WM_CLOSE to own overlay window hwnd=0x" + h.ToInt64().ToString("X") + " at +" + timeoutMs + "ms");
                    PostMessageW(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
                } else {
                    Console.WriteLine("[probe-wd] own overlay window not found at +" + timeoutMs + "ms (already closed)");
                }
                Thread.Sleep(Math.Max(1, graceMs));
                if (FindOwnOverlay() != IntPtr.Zero) {
                    Console.WriteLine("[probe-wd] own overlay window still alive after grace; forcing process exit 97");
                    Console.Out.Flush();
                    Environment.Exit(97);
                }
            } catch (Exception ex) {
                Console.WriteLine("[probe-wd] watchdog error: " + ex.GetType().Name + ": " + ex.Message);
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    public static void WriteFileAfter(string path, int delayMs, string content)
    {
        Thread t = new Thread(delegate() {
            try {
                Thread.Sleep(Math.Max(0, delayMs));
                File.WriteAllText(path, content, new UTF8Encoding(false));
                Console.WriteLine("[probe-ctl] rewrote " + path + " at +" + delayMs + "ms");
            } catch (Exception ex) {
                Console.WriteLine("[probe-ctl] write failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    // Appends count JSONL lines (UTF-8, no BOM), one every intervalMs.
    public static void AppendFeedLines(string path, int delayMs, int intervalMs, int count, int firstId)
    {
        Thread t = new Thread(delegate() {
            try {
                Thread.Sleep(Math.Max(0, delayMs));
                for (int i = 0; i < count; i++) {
                    string line = "{\"id\":" + (firstId + i) + ",\"ts\":0,\"u\":\"probe\",\"t\":\"probe-live-" + (i + 1) +
                        " \u5B9E\u65F6\u5F39\u5E55\",\"k\":\"chat\"}\n";
                    File.AppendAllText(path, line, new UTF8Encoding(false));
                    if (i == 0 || (i + 1) % 50 == 0 || i == count - 1) {
                        Console.WriteLine("[probe-ctl] appended feed line " + (i + 1) + "/" + count);
                    }
                    Thread.Sleep(Math.Max(1, intervalMs));
                }
            } catch (Exception ex) {
                Console.WriteLine("[probe-ctl] feed append failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    // Post WM_HOTKEY (wParam = hotkey id 1) to the overlay window after delayMs.
    public static void PostHotkeyAfter(int delayMs)
    {
        Thread t = new Thread(delegate() {
            try {
                Thread.Sleep(Math.Max(1, delayMs));
                IntPtr h = FindOwnOverlay();
                if (h != IntPtr.Zero) {
                    PostMessageW(h, 0x0312, new IntPtr(1), IntPtr.Zero);
                    Console.WriteLine("[probe-ctl] posted WM_HOTKEY(id=1) to own overlay window at +" + delayMs + "ms");
                } else {
                    Console.WriteLine("[probe-ctl] WM_HOTKEY: own overlay window not found at +" + delayMs + "ms");
                }
            } catch (Exception ex) {
                Console.WriteLine("[probe-ctl] WM_HOTKEY post failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    public static void StartShot(string path, int delayMs)
    {
        Thread t = new Thread(delegate() {
            try {
                Thread.Sleep(delayMs);
                int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
                using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                using (Graphics g = Graphics.FromImage(bmp)) {
                    g.CopyFromScreen(0, 0, 0, 0, new Size(w, h));
                    bmp.Save(path, ImageFormat.Png);
                }
                Console.WriteLine("[shot] saved " + path + " " + w + "x" + h);
            } catch (Exception ex) {
                Console.WriteLine("[shot] failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        });
        t.IsBackground = true;
        t.Start();
    }
}
'@
try {
  Add-Type -TypeDefinition $ctlSrc -ReferencedAssemblies 'System.Drawing'
} catch {
  Write-Host ("[probe] helper compile failed: " + $_.Exception.Message)
  exit 1
}

# ---------------------------------------------------------------------------
# Cross-process click-through check: a SEPARATE powershell process waits for
# the overlay window, then calls WindowFromPoint at several screen points while
# the overlay is on screen. Same-process / same-thread WindowFromPoint is not
# a valid test (HTTRANSPARENT falls through only for same-thread windows), so
# this child process is the closest proxy for a real click from another app.
# ---------------------------------------------------------------------------
$hitScriptPath = Join-Path $rtFull 'hitprobe.ps1'
$hitOut = Join-Path $rtFull 'hitprobe-result.txt'
$hitSrc = @'
param([int]$TimeoutMs = 8000, [string]$OutFile = "", [int]$OwnerPid = 0)
$ErrorActionPreference = 'Stop'
$cs = @"
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class HitProbe
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int n);

    // Only the overlay window owned by OwnerPid (the probe process): a title-only
    // lookup could test/close the production overlay of another process.
    static IntPtr FindOwnedOverlay(uint ownerPid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == ownerPid) {
                StringBuilder sb = new StringBuilder(64);
                GetWindowTextW(h, sb, 64);
                if (sb.ToString() == "danmaku-gpu") { found = h; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static void Run(int timeoutMs, string outFile, int ownerPid)
    {
        StringBuilder sb = new StringBuilder();
        Stopwatch sw = Stopwatch.StartNew();
        IntPtr h = IntPtr.Zero;
        while (sw.ElapsedMilliseconds < timeoutMs) {
            h = FindOwnedOverlay((uint)ownerPid);
            if (h != IntPtr.Zero) break;
            Thread.Sleep(100);
        }
        if (h == IntPtr.Zero) {
            sb.AppendLine("found=0");
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
            return;
        }
        sb.AppendLine("found=1 ownerPid=" + ownerPid + " hitprobePid=" + Process.GetCurrentProcess().Id);
        Thread.Sleep(1200);   // let the render thread present at least a few frames
        long ex = GetWindowLongPtrW(h, -20).ToInt64();
        sb.AppendLine("hwnd=0x" + h.ToInt64().ToString("X") + " exstyle=0x" + ex.ToString("X8") +
            " layered=" + ((ex & 0x00080000L) != 0) +
            " transparent=" + ((ex & 0x00000020L) != 0) +
            " noredirection=" + ((ex & 0x00200000L) != 0));
        int w = GetSystemMetrics(0), hgt = GetSystemMetrics(1);
        int[] xs = new int[] { w / 2, w / 4, w * 3 / 4 };
        int[] ys = new int[] { hgt / 2, hgt / 4, hgt / 2 };
        for (int i = 0; i < xs.Length; i++) {
            POINT pt; pt.X = xs[i]; pt.Y = ys[i];
            IntPtr wfp = WindowFromPoint(pt);
            sb.AppendLine("point=" + xs[i] + "," + ys[i] + " wfp=0x" + wfp.ToInt64().ToString("X") + " isSelf=" + (wfp == h));
        }
        File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
    }
}
"@
Add-Type -TypeDefinition $cs
[HitProbe]::Run($TimeoutMs, $OutFile, $OwnerPid)
'@
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[IO.File]::WriteAllText($hitScriptPath, $hitSrc, $utf8NoBom)
if (Test-Path -LiteralPath $hitOut) { Remove-Item -LiteralPath $hitOut -Force }
$hitProc = $null
try {
  $hitPsi = New-Object System.Diagnostics.ProcessStartInfo
  $hitPsi.FileName = 'powershell.exe'
  $hitPsi.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $hitScriptPath + '" -TimeoutMs ' + [string]([Math]::Min([Math]::Max(1000, $Seconds * 1000), 8000)) + ' -OutFile "' + $hitOut + '" -OwnerPid ' + [string]$PID
  $hitPsi.UseShellExecute = $false
  $hitPsi.CreateNoWindow = $true
  $hitProc = [System.Diagnostics.Process]::Start($hitPsi)
  Write-Host ("[probe] hitprobe child started pid=" + $hitProc.Id + " (foreign-process WindowFromPoint test)")
} catch {
  Write-Host ("[probe] WARN hitprobe child failed to start: " + $_.Exception.Message)
}

# ---------------------------------------------------------------------------
# Arm helpers
# ---------------------------------------------------------------------------
$timeoutMs = [Math]::Max(300, $Seconds * 1000)
[GpuProbeCtl]::Watchdog($timeoutMs, 5000)
Write-Host ("[probe] watchdog armed: WM_CLOSE to danmaku-gpu at +" + $timeoutMs + "ms")

if (-not $Demo -and $FeedLines -gt 0) {
  [GpuProbeCtl]::AppendFeedLines($feedPath, $FeedDelayMs, $FeedIntervalMs, $FeedLines, 1000)
  Write-Host ("[probe] feed writer armed: " + $FeedLines + " lines, first at +" + $FeedDelayMs + "ms, every " + $FeedIntervalMs + "ms")
}

if ($HotCfg) {
  $hotOpacityStr = ([double]$HotOpacity).ToString('0.0##', $inv)
  $hotJson = '{"region":"' + $Region + '","fontSize":' + $FontSize + ',"opacity":' + $hotOpacityStr + ',"speed":' + $speedStr + ',"laneGap":' + $HotLaneGap + ',"queuePolicy":"' + $HotPolicy + '"}'
  [GpuProbeCtl]::WriteFileAfter($cfgPath, $HotDelayMs, $hotJson)
  Write-Host ("[probe] hot cfg armed at +" + $HotDelayMs + "ms: " + $hotJson)
}

if (-not [string]::IsNullOrWhiteSpace($ShotPath)) {
  $d = $ShotDelayMs
  if ($d -le 0) { $d = [int][Math]::Max(1500, ($Seconds * 1000) * 0.45) }
  [GpuProbeCtl]::StartShot($ShotPath, $d)
  Write-Host ("[probe] screenshot armed at +" + $d + "ms -> " + $ShotPath)
}

$env:DANMAKU_GPU_DEBUG = '1'
Write-Host "[probe] DANMAKU_GPU_DEBUG=1 (verbose [gpu] logs)"
if ($SelfTestInitFail) {
  $env:DANMAKU_GPU_SELFTEST_INITFAIL = '1'
  Write-Host "[probe] SELFTEST: forcing GPU init failure (expect exit code 10)"
} else {
  $env:DANMAKU_GPU_SELFTEST_INITFAIL = ''
}
if ($SelfTestAdapterFail) {
  $env:DANMAKU_GPU_SELFTEST_ADAPTERFAIL = '1'
  Write-Host ("[probe] SELFTEST: forcing explicit adapter (" + $Adapter + ") failure (expect fallback to auto, exit code 0)")
} else {
  $env:DANMAKU_GPU_SELFTEST_ADAPTERFAIL = ''
}
if ($SelfTestHotkeyMs -gt 0) {
  [GpuProbeCtl]::PostHotkeyAfter($SelfTestHotkeyMs)
  Write-Host ("[probe] SELFTEST: WM_HOTKEY(id=1) will be posted at +" + $SelfTestHotkeyMs + "ms (expect early exit code 0)")
}

if ($ForceTimerPace) {
  $env:DANMAKU_GPU_SELFTEST_PACE = 'timer'
  Write-Host "[probe] SELFTEST: forcing 90fps timer pacing (compositor clock skipped)"
}

# ---------------------------------------------------------------------------
# Run the GPU overlay (12-arg contract + adapter mode)
# ---------------------------------------------------------------------------
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$code = 1
try {
  $code = [GpuOverlay]::Run($FontSize, $Speed, $MaxItems, $Opacity, $Margin, $Region, [bool]$Demo, $DemoInterval, [bool]$Stats, $feedPath, $statsPath, $cfgPath, $Adapter)
} catch {
  Write-Host ("[probe] Run threw: " + $_.Exception.GetType().Name + ": " + $_.Exception.Message)
  if ($_.Exception.InnerException) {
    Write-Host ("[probe] inner: " + $_.Exception.InnerException.Message)
  }
  $code = 1
}
$sw.Stop()
Write-Host ("[probe] wall=" + [math]::Round($sw.Elapsed.TotalSeconds, 2) + "s exit code = " + $code)

# ---------------------------------------------------------------------------
# Post-run checks
# ---------------------------------------------------------------------------
try {
  $left = [GpuProbeCtl]::FindOverlay()
  Write-Host ("[probe] leftover window: hwnd=0x" + ([int64]$left).ToString('X') + " (0 = none)")
} catch {
  Write-Host ("[probe] leftover window check failed: " + $_.Exception.Message)
}

if (Test-Path -LiteralPath $statsPath) {
  $raw = [IO.File]::ReadAllText($statsPath, [Text.Encoding]::UTF8)
  Write-Host ("[probe] stats=" + $raw)
  $missing = @()
  foreach ($k in @('onscreen','queued','lanes','lanesUsed','dropQueue','dropOld','fps','region','renderer','opacity','at','dropFull','queuePolicy','adapter','adapterMode')) {
    if ($raw -notmatch ('"' + $k + '"\s*:')) { $missing += $k }
  }
  if ($missing.Count -eq 0) {
    Write-Host "[probe] stats fields: all 15 present"
  } else {
    Write-Host ("[probe] stats MISSING fields: " + ($missing -join ','))
  }
  if ($raw -match '"adapter"\s*:\s*"([^"]*)"') {
    Write-Host ("[probe] stats adapter=" + $Matches[1])
  } else {
    Write-Host "[probe] stats adapter is EMPTY (no GPU adapter?)"
  }
  if ($raw -match '"adapterMode"\s*:\s*"([^"]*)"') {
    Write-Host ("[probe] stats adapterMode=" + $Matches[1] + " (requested " + $Adapter + ")")
  }
  if ($raw -match '"renderer"\s*:\s*"gpu"') {
    Write-Host "[probe] stats renderer=gpu OK"
  } else {
    Write-Host "[probe] stats renderer is NOT gpu"
  }
} else {
  Write-Host ("[probe] stats file missing: " + $statsPath)
}

if (Test-Path -LiteralPath $cfgPath) {
  Write-Host ("[probe] cfg at exit=" + [IO.File]::ReadAllText($cfgPath, [Text.Encoding]::UTF8))
}
if (-not [string]::IsNullOrWhiteSpace($ShotPath)) {
  Write-Host ("[probe] shot=" + $ShotPath + " exists=" + (Test-Path -LiteralPath $ShotPath))
}

if ($null -ne $hitProc) {
  try {
    if (-not $hitProc.WaitForExit(6000)) {
      Write-Host "[probe] WARN hitprobe child did not exit in time; killing"
      try { $hitProc.Kill() } catch { }
    }
  } catch { }
}
if (Test-Path -LiteralPath $hitOut) {
  $hitText = [IO.File]::ReadAllText($hitOut, [Text.Encoding]::UTF8)
  foreach ($line in ($hitText -split "`r?`n")) {
    if (-not [string]::IsNullOrWhiteSpace($line)) { Write-Host ("[probe] hitprobe: " + $line) }
  }
  if ($hitText -match 'isSelf=True') {
    Write-Host "[probe] CLICK-THROUGH: FAIL (foreign-process WindowFromPoint hit the overlay window)"
  } elseif ($hitText -match 'isSelf=False') {
    Write-Host "[probe] CLICK-THROUGH: PASS (foreign-process WindowFromPoint skipped the overlay window)"
  } else {
    Write-Host "[probe] CLICK-THROUGH: UNKNOWN (no hitprobe samples)"
  }
} else {
  Write-Host "[probe] CLICK-THROUGH: UNKNOWN (hitprobe result file missing)"
}

exit $code
