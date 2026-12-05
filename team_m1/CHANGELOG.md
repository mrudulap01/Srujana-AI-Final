# Changelog
## 1.0.0-rc5 (verified on Windows Python 3.13.9, SQLite)
- `models_api.py`: added `"synthetic_ground_truth"`, `"expert_annotation"`, `"synthetic_inserted"` to `PROVENANCE`; allowed downloading `centerlines.json` and `*_collision.glb` while keeping strict path-traversal guards.
- `tests/test_api.py`: fixed module-reload order in fixture so `test_patient_pseudonymisation_and_phi_rejected` passes on first import; added tests for new provenances, `tumor`/`cyst` types, and `centerlines.json` / `*_collision.glb` downloads.
- `tests/test_pipeline_dicom.py`: skip read-only permission check in `test_original_files_preserved_with_checksums` only when running as root (`geteuid == 0`).
- `scripts/e2e_unity_like.py`: added `requests`-only Unity simulation E2E client (patient/study lookup, GLB+centerlines download, 20-event batch, session end, report & PDF verification).
- Verified: 46/46 pure tests + 60/60 full `pytest` suite passing; real C4KC-KiTS `case_00064` DICOM series processed & validated (Contract 1 + Member 2 validator); live `uvicorn` uploads tested for `m2_synthetic` (201, SHA-256 verified), `m2_real_ai_one_case` (201), and `kits23_real` (422 pseudonym/ID check).

## 1.0.0-rc1 (release candidate)
- CT pipeline: DICOM scan/validate/preserve, HU, RAS+ geometry (tilt/oblique handled), preprocessing, NIfTI + ct_metadata.json (Contract 1).
- Backend: patients, studies (+DICOM zip, radiology report upload), async processing jobs, model packages (Contract 3 validation), sessions/events (Contract 4), reports (JSON + PDF), staff login (scrypt + JWT), audit log, Stone table.
- 46 tests executable without extra libraries (pass); DICOM-file and API tests written, pending first run on a full install.
- `scripts/first_run_check.py` one-command environment + pipeline check.
## Known limits
- **PostgreSQL: NOT TESTED** (Docker not installed in verification environment; SQLite verified).
- No Alembic migrations (tables created with `create_all`). No separate Procedures/Results tables (results = reports).
- Encryption at rest is not implemented in code - see `docs/02_DEPLOYMENT_AND_SECURITY.md`.
- TotalSegmentator on real patient CT not executed inside `team_m1` tests (tested with synthetic/stubbed inputs and Member 1 CT pipeline on real C4KC-KiTS DICOM).
