@echo off
rem Task Planner automated test run. Double-click this file; do not run it as administrator.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-TaskPlannerTests.ps1"
echo.
pause
