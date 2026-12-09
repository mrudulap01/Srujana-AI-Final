@echo off
setlocal
cd /d "%~dp0kits_pipeline"

if not exist ".venv\Scripts\streamlit.exe" (
    echo ERROR: kits_pipeline\.venv not found. Create it and install requirements.txt first.
    pause
    exit /b 1
)

echo Starting SurgiTwin Console on http://localhost:8501 ...
".venv\Scripts\streamlit.exe" run app.py --server.port 8501
