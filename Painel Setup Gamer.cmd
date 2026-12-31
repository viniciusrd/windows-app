@echo off
setlocal
cd /d "%~dp0"
set "widget=bin\Release\net8.0-windows10.0.19041.0\Painel Setup Gamer.exe"
if not exist "%widget%" (
    dotnet build Luz.csproj -c Release
    if errorlevel 1 (
        pause
        exit /b 1
    )
)
start "" "%widget%"
