# Changelog
## 1.0.0-rc1 (release candidate)
- CT pipeline: DICOM scan/validate/preserve, HU, RAS+ geometry (tilt/oblique handled), preprocessing, NIfTI + ct_metadata.json (Contract 1).
- Backend: patients, studies (+DICOM zip, radiology report upload), async processing jobs, model packages (Contract 3 validation), sessions/events (Contract 4), reports (JSON + PDF), staff login (scrypt + JWT), audit log, Stone table.
- 46 tests executable without extra libraries (pass); DICOM-file and API tests written, pending first run on a full install.
- `scripts/first_run_check.py` one-command environment + pipeline check.
## Known limits
- Not yet run: real pydicom/nibabel, FastAPI/SQLAlchemy backend, PostgreSQL, any real patient CT.
- No Alembic migrations (tables created with create_all). No Procedures/Results tables (results = reports).
- Encryption at rest is not implemented in code - see docs/02_DEPLOYMENT_AND_SECURITY.md.
