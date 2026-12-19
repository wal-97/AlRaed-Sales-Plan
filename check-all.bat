@echo off
rem Full check of the program: build, every automated test, and the screen check, then an Arabic report.
rem Options: -SkipUi (no screen check, faster)  -Server <name>  -NoOpen
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\check-all.ps1" %*
echo.
pause
