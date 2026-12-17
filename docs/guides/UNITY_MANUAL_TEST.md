# SurgiTwin Integrated — Editor Setup & End-to-End Manual Test Guide

Follow these steps in order in the Unity Editor (`6000.3.28f1`) and PowerShell to assemble the scenes and test the full flow across all three model packages.

---

## Part A: One-Time Scene Setup in Unity Editor

Open **`D:\Srujana AI final\unity\integrated`** in Unity **`6000.3.28f1`**. Run these menu items **in exact order** (do not skip saving each scene):

1. **Register Build Scenes:**
   - Click **`SurgiTwin > Register Scenes`**.
   - Open **File > Build Profiles** (or **Build Settings**) and verify the Scenes In Build list contains in order:
     1. `Assets/Scenes/MainMenu.unity`
     2. `Assets/Scenes/PatientSelection.unity`
     3. `Assets/Scenes/SurgicalEnvironment.unity`
     4. `Assets/Scenes/Sandbox.unity`

2. **Build Main Menu:**
   - In the Project window, double-click **`Assets/Scenes/MainMenu.unity`**.
   - Click **`SurgiTwin > Build Main Menu`**.
   - Verify `Canvas/SurgiTwinMainMenuUI` appears with title `"SurgiTwin - RIRS research prototype"`, **Start**, **Quit**, and footer `"Research prototype - not for clinical use"`.
   - Save the scene (**Ctrl+S**).

3. **Build Patient Selection UI:**
   - Double-click **`Assets/Scenes/PatientSelection.unity`**.
   - Click **`SurgiTwin > Build Patient Selection UI`**.
   - Verify `Canvas/SurgiTwinPatientSelectionUI` (left scrollable study list, right detail panel, top-right status chip, **Back**, **Refresh**, **Load model and open surgical view**) and `PatientSelectionController` + `BackendClient` are present and wired.
   - Save the scene (**Ctrl+S**).

4. **Add Surgical Integration Objects & Session HUD:**
   - Double-click **`Assets/Scenes/SurgicalEnvironment.unity`**.
   - Click **`SurgiTwin > Add Surgical Integration Objects`**.
   - Verify:
     - `SurgiTwinIntegration` exists with `BackendClient`, `SimulationSessionRecorder`, `EndoscopeCameraRig`, and `SessionHud`.
     - `Canvas/SurgiTwinSessionHudUI` exists with the persistent `"RESEARCH PROTOTYPE - NOT FOR CLINICAL USE"` banner, top-right status chip, **End session and generate report**, and **Back to patient list** buttons.
     - Verify `SyntheticBanner` (`SyntheticDataBanner` component) in the scene has its `packageLoader` assigned to `PatientModelPackageLoader`.
   - *(Optional for Endoscope PIP)*: Assign `EndoscopeCameraRig.tip` to a tip `Transform` (or later `ScopeController.tip`).
   - Save the scene (**Ctrl+S**).

---

## Part B: Start `team_m1` Backend & Seed the Three Studies

### 1. Start `uvicorn` (PowerShell Window 1)

```powershell
cd "D:\Srujana AI final\team_m1"
.\.venv\Scripts\Activate.ps1   # or your Python 3.11+ venv with team_m1\requirements.txt
$env:DATABASE_URL = "sqlite:///./surgitwin_unity_test.db"
$env:STORAGE_ROOT = "./data/studies_unity_test"
$env:REQUIRE_AUTH = "1"
$env:API_KEYS = "svc-key:service,doc-key:doctor"
uvicorn backend.app.main:app --host 127.0.0.1 --port 8000
```

Wait until you see `Uvicorn running on http://127.0.0.1:8000`.

### 2. Seed `STUDY-SYN-001`, `STUDY-K064`, and `STUDY-TS-EXAMPLE` (PowerShell Window 2)

```powershell
cd "D:\Srujana AI final\team_m1"
.\.venv\Scripts\python.exe -c @"
import io, pathlib, zipfile, requests

base = 'http://127.0.0.1:8000'
H = {'X-API-Key': 'svc-key'}
root = pathlib.Path(r'D:\Srujana AI final\model_packages')

cases = [
    ('ST-TEST-SYN', 'STUDY-SYN-001', root / 'm2_synthetic'),
    ('ST-K064',     'STUDY-K064',    root / 'kits23_real'),
    ('ST-REAL-001', 'STUDY-TS-EXAMPLE', root / 'm2_real_ai_one_case'),
]

for pid, sid, folder in cases:
    requests.post(f'{base}/api/patients', json={'patient_id': pid}, headers=H)
    requests.post(f'{base}/api/studies', json={'patient_id': pid, 'study_id': sid}, headers=H)
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w', zipfile.ZIP_DEFLATED) as z:
        for p in sorted(folder.iterdir()):
            if p.is_file() and (p.suffix == '.glb' or p.name in ('metadata.json', 'centerlines.json')):
                z.write(p, f'patient_model/{p.name}')
    r = requests.post(f'{base}/api/models', data={'study_id': sid},
                      files={'file': (f'{sid}.zip', buf.getvalue())}, headers=H)
    print(pid, sid, '->', r.status_code, r.json().get('model_id'))
"@
```

Confirm all three print `201 MODEL-...`.

---

## Part C: End-to-End Play Mode Test Checklist

### 1. Offline Fallback Check (Backend Stopped, Optional First Pass)
1. Stop `uvicorn` temporarily, open **`MainMenu.unity`**, press **Play**.
2. Click **Start** → opens `PatientSelection`.
3. Verify status chip shows **`BACKEND: OFFLINE (mock data)`** and Console logs **one** fallback warning.
4. Select `STUDY-SYN-001` and click **Load model and open surgical view** → opens `SurgicalEnvironment`, HUD shows **`OFFLINE`**.
5. Click **End session and generate report** → HUD explains that a report requires the backend and shows the local `session_events_OFFLINE-*.jsonl` path.
6. Click **Back to patient list**, exit **Play Mode**, and restart `uvicorn` from Part B.

### 2. Online Flow — Test All 3 Seeded Studies
Open **`MainMenu.unity`**, press **Play**, click **Start**, and confirm the status chip shows **`BACKEND: ONLINE`**. Repeat steps (a)–(e) for each study:

#### Case 1: `STUDY-SYN-001` (`ST-TEST-SYN` — synthetic test package + centerlines)
- **(a) Select row:** Right panel shows `is_synthetic: True`, 5 structures (`kidney_right`, `kidney_left` = `synthetic_ground_truth`; `stone_001..003` = `threshold_derived`), and `SYNTHETIC TEST DATA - not a patient scan`.
- **(b) Load:** Click **Load model and open surgical view** → downloads 7 files (including `centerlines.json`) to `persistentDataPath\models\<model_id>\` and loads `SurgicalEnvironment`.
- **(c) Banners:** Verify persistent `"RESEARCH PROTOTYPE - NOT FOR CLINICAL USE"` label AND `SyntheticDataBanner` showing `"SYNTHETIC TEST DATA - not a patient scan"` (must **not** mention KiTS23).
- **(d) Endoscope PIP:** Verify bottom-right preview panel renders; press **`Tab`** to swap main/endoscope views and press **`Tab`** again to restore.
- **(e) Session & Report:** Verify top-right HUD shows `ST-TEST-SYN | STUDY-SYN-001 | SESSION-... | ONLINE`. Click **End session and generate report** → saves PDF to `persistentDataPath\reports\REPORT-*.pdf`, prints summary on HUD, and opens the PDF (`ST-TEST-SYN` + `SYNTHETIC` warning). Click **Back to patient list**.

#### Case 2: `STUDY-K064` (`ST-K064` — public CT annotations + synthetic inserted stone)
- **(a) Select row:** Right panel shows `is_synthetic: True`, 5 structures (`kidney_left`, `kidney_right`, `tumor`, `cyst` = `expert_annotation`; `stone_001` = `synthetic_inserted`), and `data_warning` mentioning `KiTS23 case_00064` + synthetic `stone_001`.
- **(b) Load:** Click **Load model and open surgical view** → downloads 6 files and opens `SurgicalEnvironment`.
- **(c) Banners:** Verify `SyntheticDataBanner` shows the `KiTS23` + synthetic `stone_001` `data_warning` from metadata, alongside `"RESEARCH PROTOTYPE - NOT FOR CLINICAL USE"`.
- **(d) Report & Back:** Click **End session and generate report** → verifies PDF opens cleanly; click **Back to patient list**.

#### Case 3: `STUDY-TS-EXAMPLE` (`ST-REAL-001` — one real CT, TotalSegmentator AI kidneys)
- **(a) Select row:** Right panel shows `is_synthetic: False`, structures (`kidney_right`, `kidney_left` = `ai_generated`; `stone_001..003` = `threshold_derived`).
- **(b) Load:** Click **Load model and open surgical view** → downloads 6 files and opens `SurgicalEnvironment`.
- **(c) Banners:** Verify `SyntheticDataBanner` is **empty/hidden** (`is_synthetic` is `false`), while `"RESEARCH PROTOTYPE - NOT FOR CLINICAL USE"` remains visible.
- **(d) Report:** Click **End session and generate report** → verifies PDF opens with `ST-REAL-001` and clinical disclaimer; exit **Play Mode**.
