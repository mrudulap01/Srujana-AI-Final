# Member 1 – Review of all received material, findings, and status

Reviewed: `SurgiTwin_division.pdf` (4-member plan), `surgitwin (1).docx` (SRS v1.0, all 20 sections),
`SurgiTwin_Member_2.zip` (Member 2's contracts, schema, synthetic case, validator).

## 1. What Member 1 owns (from the PDF) and where it lives

| PDF module | Implemented in | Verified here? |
|---|---|---|
| 1 Patient data (pseudonym ID, study, status, model refs) | `backend/app/models.py`, `schemas.py`, `routers/patients.py`, `studies.py` | compiled only |
| 2 DICOM handling (read, series, validate, preserve originals) | `surgitwin_ct/dicom_io.py` | validation logic **tested**; file reading not run (no pydicom) |
| 3 HU conversion (per-slice slope/intercept, padding, clip) | `surgitwin_ct/hu.py` | **tested** |
| 4 Volume reconstruction (sort by position, spacing, orientation, position, NIfTI) | `geometry.py`, `pipeline.py`, `export.py` | geometry **tested**; NIfTI write not run (no nibabel) |
| 5 Preprocessing (denoise, normalise, window, resample, orientation) + before/after comparison | `preprocess.py` | **tested** |
| 6 Backend (FastAPI/PostgreSQL/SQLAlchemy/Pydantic) | `backend/app/*` | compiled only |
| 7 Tests | `tests/` | 46 run & pass; 3 files need libs not installable here |

**Test status, honestly:** this sandbox had no network, so pydicom, nibabel, SimpleITK, FastAPI, SQLAlchemy and pytest could
not be installed. 38 tests (geometry, HU, preprocessing, DICOM-series validation, full fake-DICOM → RAS volume
incl. gantry tilt and left/right mirroring, report metrics) were executed and pass. `tests/test_pipeline_dicom.py`
and `tests/test_api.py` are written but **have not been run** – run `pytest` on your machine first and expect to fix small things.

**Added in v0.3:** `tests/test_pipeline_flow_stubs.py` runs the real pipeline code (scan → validate → preserve originals → HU →
geometry/tilt → NIfTI → delivery check) through stand-ins for pydicom/nibabel that write real NIfTI-1 bytes. It proves my own logic,
not compatibility with the real libraries – `tests/test_pipeline_dicom.py` still has to be run with them.

## 2. Findings in the PDF / SRS

1. **Windowing/normalisation conflict.** PDF Modules 4–5 put "normalization and windowing" inside volume reconstruction;
   Member 2's contract forbids windowing/normalising the file they read. *Resolved:* primary `ct_volume.nii.gz` is
   never windowed/denoised/normalised; those are separate files (`ct_volume_windowed.nii.gz`, `ct_volume_denoised.nii.gz`).
   A test shows why: at a fixed HU threshold a denoised small stone looks ~29 % bigger.
2. **API list is incomplete for the other members.** The 9 PDF endpoints cannot work alone: nothing uploads DICOM,
   Member 2 has no way to hand over a model package, Unity cannot download GLB files or read a job status, and sessions
   cannot be read/ended (Module 7 of Member 3 requires "retrieve saved simulation sessions"). Added: `POST /api/studies/{id}/upload`,
   `GET /api/studies[/{id}]`, `GET /api/process/{job}`, `POST /api/models` (zip), `GET /api/models/{id}/files/{name}`,
   `GET /api/models/by-study/{study}`, `GET /api/sessions/{id}`, `GET /api/sessions/{id}/events`, `POST /api/sessions/{id}/end`, `GET /api/reports/{id}`.
3. **Event format needs Member 4's sign-off.** PDF example uses `configured_energy`; for report metrics I need
   units and a few extra keys (`configured_energy_j`, `pulse_count`, `delivered_energy_j`, `fragment_id`, `volume_mm3`, `parent_id`).
   Positions are Unity metres. Documented in `backend/app/metrics.py`.
4. **Copy-paste debris in the PDF**: web-clipping text inside Member 1's Module 2 ("ibrahimhamamci/CT-RATE · blank nifti header huggingface.co")
   and Module 4 ("Gallery - Obtaining 3D models … slicerlatinamerica.github.io"), a stray "6" under Member 4 Module 1, and UI residue
   ("Track individual deliverables 0/12"). Remove before submitting the document.
5. **SRS (docx) formatting:** stray bold markers in "Laser ****Fibre" (FR-040, Phase 8 step 2) and "Create ****RenderTexture" (Phase 7 step 2).
6. **Scope vs. PDF:** SRS is "Scope Locked" with RIRS+PCNL+ESWL; PDF is RIRS-first. Compatible – the backend `procedure` field already accepts all three.
7. **Workload:** the SRS assigns backend/integration/testing to a dedicated fifth developer; the PDF gives it to Member 1 on top of CT processing. Plan for this.
8. **SRS items not covered by the PDF's API list, still open for Member 1:** Users table + password auth (SRS 12.1, Phase 12),
   Procedures and Results tables (12.6, 12.9; results currently live in `reports.summary` JSON), PDF report output (10.3 – currently JSON),
   radiology report as PDF upload (10.1 – currently text), encryption at rest and TLS (17, 6.3). Prototype API-key roles + audit log exist; **they are not production security.**

## 3. Findings in Member 2's package

| # | Finding | Severity | Action |
|---|---|---|---|
| 1 | **Zip has no `ct_metadata.json`**, so their own `validate_ct_input.py` fails on the zip as delivered (it returns "missing …ct_metadata.json"). It is produced when `make_synthetic_case.py` is re-run. | medium | I generated a matching one: `examples/STUDY-SYN-001/processed/ct_metadata.json` (affine, spacing, shape cross-checked against the NIfTI header). |
| 2 | README/docs refer to `docs/`, `tools/`, `schemas/`, `test_data/` folders, but the zip is flat; `make_synthetic_case.py` cites a non-existent `docs/ct_metadata_spec.md`. | low | Fix paths in their repo. |
| 3 | Contract 2's mirror test depends on `build_package`, which is not delivered yet (README Step 3 unchecked). | info | Wait for it; I verified the *input* side (below). |
| 4 | Validator rejects any volume whose min HU > −500. A kidney-only cropped CT with no air would be falsely rejected. | low | Mention to Member 2; my pipeline never crops. |
| 5 | Contract 1 example has numeric `hu_rescale.slope`; scanners can vary slope per slice. | low | I write `"per_slice"` in that case (see response doc). |

**Verified correct in Member 2's material:**
- Their `ct_volume.nii.gz` passes a dependency-free Contract-1 header check (`tools/check_nifti_header.py`): int16, 160×160×120, 1.5×1.5×2.0 mm, sform=qform=code 1, RAS, HU −1024…1119.
- Its 3 stones sit where their docs say: two at +x (≈(60,−28,12) and (50,−34,−8)), one at −x (≈(−52,−30,−2)) → the data are not mirrored.
- Contract 2 axis maths: GLB map (x, z, −y) has determinant +1 (a rotation); after glTFast's Z-negation the final map has determinant −1, which is exactly the right-handed→left-handed change *without* mirroring anatomy. Their statement is correct.
- The metadata fields my exporter writes are the ones their validator requires.

## 4. What Member 1 must still do (next actions)
1. On a machine with the libraries: `pip install -r requirements.txt && pytest` and fix whatever fails.
2. Run the pipeline on a real de-identified CT (e.g. CT-RATE or a public stone dataset) and send Member 2 the `processed/` folder; ask them to run their validator on it.
3. Get Member 2 / 3 / 4 to confirm Contracts 1, 3, 4 (see `01_RESPONSE_TO_MEMBER2_CONTRACT1.md`).
4. Switch `DATABASE_URL` to PostgreSQL and add Alembic migrations (currently `create_all`).
5. DONE in v0.2: users/passwords/JWT login and PDF report (both implemented; pure parts tested). STILL OPEN: encryption at rest, TLS (deployment), Alembic migrations, Procedures/Results tables, radiology-report PDF upload.
