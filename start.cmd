@echo off
cd /d "%~dp0"
chcp 65001 >nul
if not defined EIKO_RESEARCH_MAP set "EIKO_RESEARCH_MAP=F:\研究\stream-memory-lab\research_map"
start "" "%EIKO_RESEARCH_MAP%\..\EIKO.exe" --home
