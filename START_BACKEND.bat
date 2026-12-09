@echo off
setlocal
cd /d "%~dp0team_m1"

if not exist ".venv\Scripts\uvicorn.exe" (
    echo ERROR: team_m1\.venv not found. Create it and install requirements.txt first.
    pause
    exit /b 1
)

set "DATABASE_URL=sqlite:///./surgitwin.db"
set "STORAGE_ROOT=./data/studies"
set "API_KEYS=svc-key:service,doc-key:doctor"
set "REQUIRE_AUTH=1"
if exist "D:\ts_env\Scripts\TotalSegmentator.exe" set "SURGITWIN_TOTALSEG=D:\ts_env\Scripts\TotalSegmentator.exe"

echo Starting SurgiTwin Backend on http://127.0.0.1:8000 (Docs: http://127.0.0.1:8000/docs) ...
".venv\Scripts\uvicorn.exe" backend.app.main:app --reload --host 127.0.0.1 --port 8000
