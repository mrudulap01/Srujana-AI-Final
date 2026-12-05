# SurgiTwin – Member 1 workspace (CT Processing, Patient Data & Backend)

```
surgitwin_ct/   DICOM → HU → RAS+ NIfTI + ct_metadata.json   (Contract 1, agreed with Member 2)
backend/app/    FastAPI + SQLAlchemy + Pydantic API             (patients, studies, jobs, models, sessions, events, reports)
tests/          pure tests (run anywhere) + DICOM/API tests (need libs)
tools/          check_nifti_header.py (no deps), make_metadata_for_nifti.py, Member 2's validator (copy)
examples/       Member 2's synthetic volume + the ct_metadata.json that was missing from their zip
docs/           00 review & findings · 01 response to Member 2 · 02 deployment & security · 03 first-run runbook
```

> **Start here:** `docs/03_FIRST_RUN_RUNBOOK.md` - run `python scripts/first_run_check.py` and send me any FAIL lines.

## Setup
Requires **Python 3.10+** (uses `X | None` type syntax).
```bash
python -m venv .venv && source .venv/bin/activate        # Windows: .venv\Scripts\activate
pip install -r requirements.txt
python scripts/run_pure_tests.py     # 46 tests; runs without pydicom/nibabel (uses small stand-ins in tests/stubs)
pytest                               # everything (DICOM + API tests need pydicom/nibabel/fastapi/httpx)
```

## Process a CT
```bash
python -m surgitwin_ct.cli process path/to/dicom_folder --patient-id ST-P001 --study-id STUDY-001 --out studies
python -m surgitwin_ct.cli validate studies/STUDY-001/processed
python tools/validate_ct_input_member2.py studies/STUDY-001/processed     # Member 2's own validator
```
Output: `studies/STUDY-001/original/` (untouched copies + SHA-256 `manifest.json`, read-only) and `processed/`
(`ct_volume.nii.gz`, `ct_metadata.json`, `ct_volume_windowed.nii.gz`, `processing_report.json`).

## Run the API
```bash
export DATABASE_URL=sqlite:///./surgitwin.db       # PostgreSQL: postgresql+psycopg://user:pw@localhost/surgitwin
export STORAGE_ROOT=./data/studies
export API_KEYS="svc-key:service,doc-key:doctor"   # simple keys; or REQUIRE_AUTH=1 + ADMIN_USERNAME/ADMIN_PASSWORD for logins; neither = DEV MODE
# PostgreSQL: cp .env.example .env && docker compose up -d  (then use DATABASE_URL from .env)
uvicorn backend.app.main:app --reload              # docs at http://localhost:8000/docs
```
| Method | Endpoint | Purpose |
|---|---|---|
| POST/GET | `/api/patients`, `/api/patients/{id}` | register (pseudonym only; extra fields rejected) / list / detail |
| POST/GET | `/api/studies`, `/api/studies/{id}` | register / list / detail |
| POST | `/api/studies/{id}/upload` | DICOM zip (streamed, zip-slip + size guarded) |
| POST | `/api/studies/{id}/radiology-report` | radiology report: PDF file or plain text |
| POST/GET | `/api/process`, `/api/process/{job}` | start async processing / job status |
| POST | `/api/models` | Member 2 uploads `patient_model.zip` (validated against Contract 3; wrong-patient package rejected) |
| GET | `/api/models/{id}`, `/api/models/{id}/files/{name}`, `/api/models/by-study/{study}` | metadata + GLB download for Unity |
| POST/GET | `/api/sessions`, `/api/sessions/{id}`, `/api/sessions/{id}/events`, `POST …/end` | sessions + Contract 4 events (single or batch ≤1000) |
| POST/GET | `/api/reports`, `/api/reports/{id}`, `/api/reports/{id}/pdf` | metrics from events (JSON) + printable PDF |
| POST/GET | `/api/auth/login`, `/api/auth/users` (admin), `/api/auth/me` | staff accounts, scrypt passwords, 8 h JWT, lockout after 5 failures |

## Checklist vs PDF deliverables (12)
Patient metadata structure ✅ · DICOM upload & validation ✅ · DICOM reader ✅ · HU conversion ✅ · 3D volume ✅ · Preprocessing ✅ ·
NIfTI export ✅ · FastAPI ✅ · PostgreSQL ⚠ (docker-compose + config ready; **NOT TESTED** — Docker unavailable, no Alembic migrations) · Patient/study APIs ✅ ·
Automated tests ✅ (46 pure tests + 60 full `pytest` suite passing on SQLite/pydicom/nibabel; `scripts/e2e_unity_like.py` verified against live `uvicorn`) · Technical documentation ✅ (this + docs/).
✅ = implemented and tested on SQLite / real C4KC-KiTS DICOM (`case_00064`) + `m2_synthetic`/`m2_real_ai_one_case` packages; encryption at rest and Alembic migrations remain documented limits.
