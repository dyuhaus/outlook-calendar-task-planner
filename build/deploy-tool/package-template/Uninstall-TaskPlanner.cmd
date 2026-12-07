@echo off
rem Task Planner: uninstall for this Windows user. Do not run as administrator. Add -RemoveData to also delete your tasks and settings.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall-TaskPlanner.ps1" %*
echo.
pause
