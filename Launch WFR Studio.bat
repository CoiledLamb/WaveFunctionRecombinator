@echo off
cd /d "%~dp0"
echo Starting WFR Studio at http://localhost:5050/ ...
start "" cmd /c "timeout /t 2 /nobreak >nul & start http://localhost:5050/"
dotnet run -c Release -- ui --port 5050
pause
