@echo off
title StepScripts Server
cd /d "%~dp0"
echo ============================================
echo   Starting StepScripts Website
echo   Site:  http://127.0.0.1:5080
echo   Admin: http://127.0.0.1:5080/admin
echo   Press Ctrl+C to stop the server.
echo ============================================
echo.
dotnet run --urls "http://127.0.0.1:5080"
pause
