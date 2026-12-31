@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"
if not defined EIKO_RESEARCH_MAP set "EIKO_RESEARCH_MAP=F:\研究\stream-memory-lab\research_map"
powershell.exe -NoProfile -NonInteractive -Command "if (Get-Process -Name EIKO -ErrorAction SilentlyContinue) { exit 2 }"
if errorlevel 1 (
  echo 请先从系统托盘选择 EIKO 的“退出客户端”，再运行此文件。当前客户端未改动。
  if /i not "%~1"=="--check" pause
  exit /b 2
)
if /i "%~1"=="--check" exit /b 0
powershell.exe -NoProfile -NonInteractive -File "%EIKO_RESEARCH_MAP%\..\configs\publish-eiko.ps1"
if errorlevel 1 (
  echo 发布未完成，请查看上方提示。
  pause
  exit /b 1
)
start "" "%EIKO_RESEARCH_MAP%\..\EIKO.exe" --home
