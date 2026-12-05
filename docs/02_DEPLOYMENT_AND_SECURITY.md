# Deployment and security notes (research prototype)

## What the code does
- Pseudonymous patient IDs only; unknown JSON fields (e.g. `name`, `dob`) are rejected; DICOM PatientName/BirthDate are never copied into metadata and a warning is raised if present.
- Staff login: scrypt-hashed passwords, 8 h JWT, lockout after 5 failures, roles admin/doctor/service. API-key mode for services.
- Audit log of every `/api` call (actor, method, path, status). Keys are never logged (only a hash prefix).
- Upload guards: size limit, zip-slip and zip-bomb checks, ID whitelist for anything used in file paths, download whitelist (.glb, metadata.json).
- Original DICOM files preserved read-only with SHA-256 manifest.

## What the code does NOT do (deployment must)
1. **Encryption in transit:** run behind HTTPS (nginx/Caddy reverse proxy). The app itself speaks plain HTTP.
2. **Encryption at rest:** use disk/volume encryption (BitLocker, LUKS, encrypted cloud volume) for `STORAGE_ROOT` and the PostgreSQL volume. Application-level file encryption is not implemented because nibabel/Slicer need plain files.
3. **Secrets:** set `SURGITWIN_SECRET`, `ADMIN_PASSWORD`, `POSTGRES_PASSWORD` from `.env`; never commit `.env`.
4. **Token revocation:** deactivating a user does not invalidate an already-issued token until it expires (8 h). Lower `TOKEN_TTL_S` if this matters.
5. **Multi-process:** the login lockout is in-memory (per process). Behind several workers, move it to the database/Redis.
6. **Real patient data** needs ethics/data-protection approval first. This system is for research use, not clinical decisions.

## Mapping to SRS database section
Patients, Studies, Users, Stones (from model metadata), Sessions, Events, Reports (= simulation results) exist. Separate Procedures and CT-model tables are folded into Study/ModelPackage/SimSession.
