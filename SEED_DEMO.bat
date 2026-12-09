@echo off
setlocal
cd /d "%~dp0team_m1"

if not exist ".venv\Scripts\python.exe" (
    echo ERROR: team_m1\.venv not found.
    pause
    exit /b 1
)

".venv\Scripts\python.exe" scripts\seed_demo_via_api.py --base-url http://127.0.0.1:8000 --api-key svc-key
set EXITCODE=%ERRORLEVEL%
if %EXITCODE% NEQ 0 (
    echo Make sure START_BACKEND.bat is running before running SEED_DEMO.bat.
)
exit /b %EXITCODE%
