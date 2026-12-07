@echo off
rem Task Planner deployment tool: makes an install package for other people's PCs. Do not run as administrator.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Make-TaskPlannerDeployment.ps1"
echo.
pause
