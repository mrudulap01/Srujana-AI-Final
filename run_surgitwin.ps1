<#
.SYNOPSIS
    Launch the complete SurgiTwin stack (FastAPI Backend + SurgiTwin Console + Unity 6 Simulator).
#>
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$TeamM1 = Join-Path $Root "team_m1"
$KitsPipeline = Join-Path $Root "kits_pipeline"
$UnityProject = Join-Path $Root "unity\integrated"
$UnityExe = "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe"
$TotalSegExe = "D:\ts_env\Scripts\TotalSegmentator.exe"

function Test-PortListening([int]$Port) {
    $conn = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
    return $null -ne $conn
}

# Ensure backend DB and demo model packages are seeded (idempotent)
Push-Location $TeamM1
try {
    & (Join-Path $TeamM1 ".venv\Scripts\python.exe") "scripts\seed_demo_packages.py"
} finally {
    Pop-Location
}

# Start FastAPI Backend (port 8000)
if (-not (Test-PortListening 8000)) {
    $tsCmd = if (Test-Path $TotalSegExe) { "set SURGITWIN_TOTALSEG=$TotalSegExe&& " } else { "" }
    $backendCmd = "/k set DATABASE_URL=sqlite:///./surgitwin.db&& set STORAGE_ROOT=./data/studies&& set API_KEYS=svc-key:service,doc-key:doctor&& $tsCmd.venv\Scripts\uvicorn.exe backend.app.main:app --reload --host 127.0.0.1 --port 8000"
    Start-Process cmd -WorkingDirectory $TeamM1 -ArgumentList $backendCmd
} else {
    Write-Host "Backend already listening on port 8000."
}

# Start SurgiTwin Console / Streamlit (port 8501)
if (-not (Test-PortListening 8501)) {
    Start-Process cmd -WorkingDirectory $KitsPipeline -ArgumentList "/k", ".venv\Scripts\streamlit.exe run app.py --server.port 8501"
} else {
    Write-Host "SurgiTwin Console already listening on port 8501."
}

# Launch Unity 6000.3.28f1 if not already running
if (-not (Get-Process Unity -ErrorAction SilentlyContinue)) {
    if (Test-Path $UnityExe) {
        Start-Process $UnityExe -ArgumentList "-projectPath", "`"$UnityProject`""
    } else {
        Write-Warning "Unity executable not found at $UnityExe"
    }
} else {
    Write-Host "Unity Editor is already running."
}

Write-Host ""
Write-Host "SurgiTwin launched:"
Write-Host "  Backend API & Docs : http://127.0.0.1:8000/docs"
Write-Host "  SurgiTwin Console  : http://localhost:8501"
Write-Host "  Unity Project      : $UnityProject"
