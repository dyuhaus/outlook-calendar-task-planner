@echo off
rem Task Planner: install for this Windows user, already set up for the organization. Do not run as administrator.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-TaskPlanner.ps1" %*
echo.
pause
