@echo off
setlocal
set "ROOT=%~dp0"

start "SurgiTwin Backend (8000)" cmd /k ""%ROOT%START_BACKEND.bat""
start "SurgiTwin Web UI (8501)" cmd /k ""%ROOT%START_CONSOLE.bat""

echo.
echo ============================================================================
echo SurgiTwin Services Starting:
echo   Main Web UI        : http://localhost:8501
echo   Backend API & Docs : http://127.0.0.1:8000/docs
echo   Seed Demo Studies  : Run SEED_DEMO.bat once the backend is up
echo   Unity Simulator    : Open Build\SurgiTwin\SurgiTwin.exe (or launch from Web UI)
echo                        or open unity\integrated in Unity 6000.3.28f1
echo   Legacy Streamlit   : Optional fallback via START_CONSOLE.bat --streamlit
echo ============================================================================
echo.
