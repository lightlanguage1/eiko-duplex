@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"
powershell.exe -NoProfile -NonInteractive -Command "if (Get-Process -Name EIKO.Native -ErrorAction SilentlyContinue) { exit 2 }"
if errorlevel 1 (
  echo 请先从系统托盘选择 EIKO 的“退出客户端”，再运行此文件。当前客户端未改动。
  if /i not "%~1"=="--check" pause
  exit /b 2
)
if /i "%~1"=="--check" exit /b 0
dotnet publish EIKO.csproj -c Release --no-restore
if errorlevel 1 (
  echo 发布未完成，请查看上方提示。
  pause
  exit /b 1
)
start "" "%~dp0bin\desktop\EIKO.Native.exe"
