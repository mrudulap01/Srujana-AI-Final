@echo off
setlocal
set "ROOT=%~dp0"

start "SurgiTwin Backend (8000)" cmd /k ""%ROOT%START_BACKEND.bat""
start "SurgiTwin Console (8501)" cmd /k ""%ROOT%START_CONSOLE.bat""

echo.
echo ============================================================================
echo SurgiTwin Services Starting:
echo   Backend API & Docs : http://127.0.0.1:8000/docs
echo   SurgiTwin Console  : http://localhost:8501
echo   Seed Demo Studies  : Run SEED_DEMO.bat once the backend is up
echo   Unity Simulator    : Open D:\Srujana-AI-Final\unity\integrated in Unity 6000.3.28f1 and press Play from Assets/Scenes/MainMenu.unity
echo ============================================================================
echo.
