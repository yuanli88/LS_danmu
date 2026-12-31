@echo off
setlocal
cd /d "%~dp0.."
title 弹幕叠加

echo ================================
echo   弹幕叠加：采集 + 透明覆盖层
echo ================================
echo.
echo   关闭方法：Ctrl + Alt + D
echo   覆盖层是鼠标穿透的，点不到，只能用快捷键关
echo.

rem WorkBuddy 自带 Node 不在系统 PATH，Explorer 双击时补进去
for /d %%D in ("%USERPROFILE%\.workbuddy\binaries\node\versions\*") do if exist "%%~D\node.exe" set "PATH=%%~D;%PATH%"
where node >nul 2>nul
if errorlevel 1 (
  echo [错误] 找不到 node 命令。
  echo        先确认 Node.js 装好了，命令行敲 node -v 应该能出版本号。
  echo.
  pause
  exit /b 1
)

if not exist "app\server.js" goto nofiles
if not exist "bin\danmaku-overlay.exe" if not exist "app\danmaku-dib.ps1" goto nofiles
if not exist "app\DibOverlay.cs" goto nofiles

echo [1/2] 启动采集端，最小化窗口，运行日志在那个窗口里
start "dyget-server" /min cmd /c "chcp 65001 >nul & node app\server.js"
ping -n 4 127.0.0.1 >nul

echo [2/2] 启动弹幕层
echo       看不到任何窗口是正常的，它是全屏透明穿透层
if exist "bin\danmaku-overlay.exe" (
  "bin\danmaku-overlay.exe"
) else (
  powershell -NoProfile -STA -ExecutionPolicy Bypass -File "app\danmaku-dib.ps1"
)
if errorlevel 1 (
  echo.
  echo [警告] 弹幕层退出时报错，错误码 %errorlevel%
)

taskkill /FI "WINDOWTITLE eq dyget-server*" /T /F >nul 2>&1
echo.
echo 已退出
ping -n 4 127.0.0.1 >nul
exit /b 0

:nofiles
echo [错误] 缺文件：app\server.js、app\DibOverlay.cs，或弹幕窗（bin\danmaku-overlay.exe / app\danmaku-dib.ps1）不在本目录下。
echo        确认 app 文件夹在项目根目录（与 bin 同级）。
echo.
pause
exit /b 1
