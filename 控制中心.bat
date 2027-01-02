@echo off
setlocal
cd /d "%~dp0danmaku-overlay"
title 弹幕控制中心

rem 用官方 Node（已入系统 PATH）；兜底补 WorkBuddy 自带的
set "PATH=C:\Users\001\nodejs;%PATH%"
for /d %%D in ("%USERPROFILE%\.workbuddy\binaries\node\versions\*") do if exist "%%~D\node.exe" set "PATH=%%~D;%PATH%"
where node >nul 2>nul
if errorlevel 1 (
  echo [错误] 找不到 node 命令。先确认 Node.js 装好了。
  pause
  exit /b 1
)

if not exist "app\server.js" goto nofiles
if not exist "app\control.html" goto nofiles

rem 已经在跑就不重复起服务，直接开控制网页
netstat -ano | findstr ":8787" | findstr "LISTENING" >nul
if not errorlevel 1 goto openui

rem 后台启动控制端，日志写到 runtime\server.log。
rem 交给 start-bg.vbs 起：它用 ShellExecute 的 SW_HIDE 给 node 一个「有控制台、但窗口
rem 不可见」的环境，本窗口才能立刻关掉。两个都不能用的方式：
rem   start /B      —— 和本窗口共用控制台，node 活着窗口就关不掉（关了会杀掉 node）
rem   完全没有控制台 —— 弹幕窗的 powershell 会以代码 5 静默退出（见 CHANGELOG 第二十节）
if not exist "runtime" mkdir "runtime"
set "HIDDEN=0"
if exist "%~dp0start-bg.vbs" (
  wscript //nologo "%~dp0start-bg.vbs" "%CD%"
  if not errorlevel 1 set "HIDDEN=1"
)
if "%HIDDEN%"=="1" goto waitloop
rem 没有隐藏启动器（VBS 丢了、wscript 被拦），直接退回共用本窗口的老办法
start "dyget-server" /B cmd /c "node app\server.js --ui > runtime\server.log 2>&1"
goto waitloop

rem 等控制端起来（最多约 15 秒），轮询端口
rem tries 不预设：set /a 对未定义的变量按 0 算，第一轮就是 1
:waitloop
set /a tries+=1
netstat -ano | findstr ":8787" | findstr "LISTENING" >nul
if not errorlevel 1 goto openui
if %tries% geq 30 goto retry
ping -n 1 127.0.0.1 >nul
goto waitloop

:retry
rem 隐藏启动没成（node 还是没起来），退回共用控制台的老办法：
rem 功能优先，代价是本窗口会一直留着
if "%HIDDEN%"=="1" if not defined RETRIED (
  echo [提示] 隐藏启动没成功，改用共用本窗口的方式重试一次。
  set "RETRIED=1"
  set "HIDDEN=0"
  set /a tries=0
  start "dyget-server" /B cmd /c "node app\server.js --ui > runtime\server.log 2>&1"
  goto waitloop
)

:failed
echo [错误] 控制端没起来，看日志：runtime\server.log
pause
exit /b 1

:openui
rem 优先用自研 WebView2 微型壳（bin\control-center.exe）；DA_UI_SHELL=0 或壳不存在时走下面的旧浏览器逻辑
if "%DA_UI_SHELL%"=="0" goto ui_legacy
if not exist "bin\control-center.exe" goto ui_legacy
start "" "bin\control-center.exe"
exit /b 0

:ui_legacy
rem 面板小窗浏览器：优先级 DA_UI_BROWSER（显式环境变量）> runtime\browser-config.json 的 uiExe / uiType > auto
rem 只改「用哪个浏览器开面板」，不动抓弹幕浏览器的配置；auto = Edge 优先，没有 Edge 用 Chrome，再不行用默认浏览器
rem 只打开控制面板，不自动拉起抓弹幕浏览器（要用时在面板里点「打开抖音」）
rem 注意：括号块是整块先展开的，别在块里 set 了又马上读；下面只用单行 if 加 goto，不在括号块里碰新变量

rem 1) 环境变量 DA_UI_BROWSER：非空且为 chrome 要 Chrome（没 Chrome 回退 Edge 再默认浏览器），其他非空值或未设都按 auto
set "UI_ENV=0"
set "UI_ASK=edge"
if defined DA_UI_BROWSER set "UI_ENV=1"
if defined DA_UI_BROWSER if /i "%DA_UI_BROWSER%"=="chrome" set "UI_ASK=chrome"

rem 2) 读 runtime\browser-config.json 的 uiType / uiExe（用 node 解析，省得在 bat 里拆 JSON）。
rem    node 起不来、文件缺失、坏 JSON、字段非法一律静默退成 auto 和空 uiExe，不报错不 pause；
rem    uiExe 里的引号/竖线/换行在 node 那边先剔掉，免得带进 bat 解析
set "UI_JSON="
for /f "usebackq delims=" %%A in (`node -e "try{const c=JSON.parse(require('fs').readFileSync(process.argv[1],'utf8').replace(/^\uFEFF/,''));const ok=c&&typeof c==='object'&&!Array.isArray(c);const t=ok&&(c.uiType==='chrome'||c.uiType==='edge')?c.uiType:'auto';let e=ok&&typeof c.uiExe==='string'?c.uiExe.trim():'';e=e.replace(/[\x22\x26\x3c\x3e\x5e\x7c\r\n]/g,'');process.stdout.write(t+'|'+e)}catch(e){process.stdout.write('auto|')}" "%~dp0danmaku-overlay\runtime\browser-config.json" 2^>nul`) do set "UI_JSON=%%A"
set "UI_TYPE=auto"
set "UI_EXE="
if defined UI_JSON for /f "tokens=1,2 delims=|" %%A in ("%UI_JSON%") do set "UI_TYPE=%%A" & set "UI_EXE=%%B"
if not defined UI_TYPE set "UI_TYPE=auto"
if /i not "%UI_TYPE%"=="chrome" set "UI_TYPE=auto"

rem 3) 探测 Edge（两个常见安装位置，顺序与原来一致）
set "EDGE="
if exist "%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe" set "EDGE=%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe"
if not defined EDGE if exist "%ProgramFiles%\Microsoft\Edge\Application\msedge.exe" set "EDGE=%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"

rem 探测 Chrome（两个常见安装位置，顺序同 Edge：先 x86 目录再 64 位目录）
set "CHROME="
if exist "%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe" set "CHROME=%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe"
if not defined CHROME if exist "%ProgramFiles%\Google\Chrome\Application\chrome.exe" set "CHROME=%ProgramFiles%\Google\Chrome\Application\chrome.exe"

:ui_probe
rem 4) 选浏览器：DA_UI_BROWSER 显式设置时压过 JSON（含 uiExe）；否则 uiExe 存在就用它；否则按 uiType 走
if "%UI_ENV%"=="1" goto ui_from_env
if defined UI_EXE if exist "%UI_EXE%" if not exist "%UI_EXE%\" goto launch_ui_exe
if "%UI_TYPE%"=="chrome" goto want_chrome
goto ui_auto

:ui_from_env
if "%UI_ASK%"=="chrome" goto want_chrome

:ui_auto
rem auto：Edge 优先，没有 Edge 用 Chrome，都没有就用默认浏览器
if defined EDGE goto launch_edge
if defined CHROME goto launch_chrome
goto launch_default

:want_chrome
rem 要 Chrome：Chrome 在就直接用；不在则回退 Edge，再不行回退默认浏览器。明确要 chrome 却没 Chrome 才提示一行
if defined CHROME goto launch_chrome
if defined EDGE goto fallback_edge
if "%UI_ENV%"=="1" echo [提示] DA_UI_BROWSER=chrome，但没找到 Chrome 也没有 Edge，改用默认浏览器打开面板。
if not "%UI_ENV%"=="1" echo [提示] 配置 uiType=chrome，但没找到 Chrome 也没有 Edge，改用默认浏览器打开面板。
goto launch_default

:fallback_edge
if "%UI_ENV%"=="1" echo [提示] DA_UI_BROWSER=chrome，但没找到 Chrome，改用 Edge 打开面板。
if not "%UI_ENV%"=="1" echo [提示] 配置 uiType=chrome，但没找到 Chrome，改用 Edge 打开面板。
goto launch_edge

:launch_ui_exe
rem JSON 里 uiExe 显式指定的 exe：给绝对路径直接开，参数同 Edge/Chrome（--app + 绝对路径 ui-profile）
if not exist "%~dp0ui-profile" mkdir "%~dp0ui-profile"
start "" "%UI_EXE%" --app=http://127.0.0.1:8787/ --user-data-dir="%~dp0ui-profile" --no-first-run --no-default-browser-check
goto ui_done

:launch_edge
rem 用户数据目录必须给绝对路径：给相对路径时 Edge 解析不出来，会弹
rem "无法读取和写入其数据目录"，或者干脆忽略这个开关挂到已有会话上。
rem 先用 %~dp0 拼出绝对路径并建好目录（上一版写的是 ..\ui-profile）。
rem 注意别在这里用 set 变量 —— 括号块是整块先展开，%UIDIR% 会拿到空值
if not exist "%~dp0ui-profile" mkdir "%~dp0ui-profile"
start "" "%EDGE%" --app=http://127.0.0.1:8787/ --user-data-dir="%~dp0ui-profile" --no-first-run --no-default-browser-check
goto ui_done

:launch_chrome
rem Chrome 同样用 --app 小窗 + 绝对路径 ui-profile（相对路径的坑同 Edge）
if not exist "%~dp0ui-profile" mkdir "%~dp0ui-profile"
start "" "%CHROME%" --app=http://127.0.0.1:8787/ --user-data-dir="%~dp0ui-profile" --no-first-run --no-default-browser-check
goto ui_done

:launch_default
start "" "http://127.0.0.1:8787/"

:ui_done

rem bat 到此结束，窗口关闭；Node 在后台继续跑
exit /b 0

:nofiles
echo [错误] 缺文件：app\server.js 或 app\control.html 不在本目录下。
echo        确认 danmaku-overlay\app 文件夹存在。
echo.
pause
exit /b 1
