@echo off
chcp 65001 >nul
setlocal
"dotnet" run --project "%~dp0EcKbdAnimProbe.csproj" -c Release -v:q -- --menu
echo.
pause