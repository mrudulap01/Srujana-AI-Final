@echo off
setlocal
cd /d "%~dp0"

if not exist ".venv\Scripts\activate.bat" (
    echo Virtual environment ".venv" not found.
    echo Run in PowerShell: python -m venv .venv ^&^& .\.venv\Scripts\Activate.ps1 ^&^& pip install -r requirements.txt
    pause
    exit /b 1
)

call ".venv\Scripts\activate.bat"
streamlit run app.py
