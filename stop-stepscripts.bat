@echo off
echo Stopping StepScripts background server...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like '*StepScripts*' -or ($_.Name -eq 'StepScripts.exe') } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"
echo StepScripts stopped.
pause
