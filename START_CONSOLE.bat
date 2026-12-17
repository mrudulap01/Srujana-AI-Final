@echo off
setlocal
cd /d "%~dp0kits_pipeline"

if /I "%~1"=="--streamlit" (
    if not exist ".venv\Scripts\streamlit.exe" (
        echo ERROR: kits_pipeline\.venv streamlit.exe not found.
        pause
        exit /b 1
    )
    echo Starting legacy SurgiTwin Streamlit Console on http://localhost:8502 ...
    ".venv\Scripts\streamlit.exe" run app.py --server.port 8502
    exit /b %ERRORLEVEL%
)

if not exist ".venv\Scripts\uvicorn.exe" (
    echo ERROR: kits_pipeline\.venv not found. Create it and install requirements.txt first.
    pause
    exit /b 1
)

echo Starting SurgiTwin Web Platform on http://localhost:8501 ...
".venv\Scripts\uvicorn.exe" web_app:app --host 127.0.0.1 --port 8501
