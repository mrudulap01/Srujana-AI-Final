# SurgiTwin Git Push Checklist (Manual Review Before Any Push)

> **Note:** No `git push` or `git remote add` was executed during integration. Review `git status` and `git diff` locally before pushing to your repository.

## 1. What to Commit
- Integrated Unity project: `unity/integrated/Assets/`, `unity/integrated/ProjectSettings/`, `unity/integrated/Packages/`
- Documentation & evidence:
  - `docs/INTEGRATION_MANIFEST.csv`
  - `docs/LOADER_DECISION.md`
  - `docs/EVENT_MAPPING.md`
  - `docs/GIT_PUSH_CHECKLIST.md`
  - `docs/logs/` (compile & smoke test logs)
  - `INTEGRATION_PROGRESS.md`, `FINAL_STATUS.md`, `README_FINAL.md`, `README.md`
- Python backend, console, and glue scripts:
  - `team_m1/`, `team_m2/`, `team_auto/`, `kits_pipeline/` (code & configs only; `.venv`, `*.db`, `data/`, `*.nii.gz`, `*.dcm` are gitignored)
- Verified model packages: `model_packages/` (must **NOT** be ignored)
- Launchers: `START_BACKEND.bat`, `START_CONSOLE.bat`, `START_ALL.bat`, `SEED_DEMO.bat`, `run_surgitwin.ps1`

## 2. What Must Remain Ignored (Never Commit)
- `_archive/` (backups and superseded duplicates)
- `unity/integrated/Library/`, `Temp/`, `Logs/`, `obj/`, `UserSettings/`, `Builds/`, `Build/`, `*.csproj`, `*.sln`, `*.slnx`
- `.venv/`, `__pycache__/`, `*.db`, `kits_pipeline/data/`, `*.nii.gz`, `*.dcm`

## 3. Commands to Verify & Commit Locally

```powershell
cd D:\Srujana-AI-Final
git status
git diff --stat
# Verify no files > 20 MB are staged:
git ls-files -z | ForEach-Object { } # or inspect git status before committing
git add -A
git commit -m "Complete M4 simulation integration and end-to-end verification"
```

## 4. Push Manually (Only When Ready)

```powershell
git remote -v
git push origin main
```
