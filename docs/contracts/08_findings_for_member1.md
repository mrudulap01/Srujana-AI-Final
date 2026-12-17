# Findings from running Member 1's v1.0.0-rc1 (nothing in their code was edited)

Run in a scratch copy with the real libraries (pydicom 3.0, nibabel 5.5, FastAPI 0.165, SQLAlchemy 2.1).

## A. Two changes needed in `backend/app/routers/models_api.py` (tested on a throwaway copy)
1. **`PROVENANCE` lacks `synthetic_ground_truth`.** Member 2's synthetic packages use it for the kidney masks (they are the
   generator's ground truth, not an AI result, and must not be labelled `ai_generated`). Current result:
   `POST /api/models -> 422`. Adding the value to the tuple makes the upload succeed (201) and every file download.
   (Real-data packages use `ai_generated` / `manually_corrected` / `threshold_derived` and upload fine today.)
2. **`centerlines.json` cannot be downloaded.** The zip is accepted and the file is listed, but `GET` returns
   `400 only .glb files and metadata.json can be downloaded`. Members 3 and 4 need it. Allow `centerlines.json` in the download
   check. (`*_collision.glb` files already work: accepted, listed, served.)

## B. Verified working
* `DICOM -> NIfTI`: Member 2 wrote the synthetic CT as DICOM with an **independent** LPS conversion and shuffled slice order.
  The pipeline output is **voxel-identical** and has **affine difference 0.0**. RAS, sform = qform, `int16`, contrast phase read.
  Left/right is not mirrored: the physical position of every voxel is preserved.
* Gantry tilt 10 degrees: resampled to an axis-aligned grid (off-diagonal exactly 0, `resampled: true`). Tilt 0.4 degree: left
  slightly oblique, consistent with the 1 degree rule. Member 2's validator now accepts both.
* Model upload: strict zip (metadata + bare .glb) and zips with extra top-level metadata keys, centerlines and collision GLBs are
  accepted. The Stone table filled correctly with volume, diameter, HU, parent kidney.
* A REAL-CT package (AI kidneys, provenance `ai_generated`, `is_synthetic: false`) uploads and downloads.
* Their 59 tests: 58 pass as a normal user, 1 error (below). The DICOM pipeline tests (5) pass with the real libraries.

## C. Test-suite issues (not product bugs)
* `tests/test_api.py` fixture: the **first** API test errors with `Table 'patients' is already defined`, because the fixture
  reloads `models` immediately after importing it for the first time. Its body (pseudonymisation and PHI rejection) therefore
  never runs. Reload only modules that were already imported before the fixture, or import `backend.app.models` at module top.
* `test_original_files_preserved_with_checksums` fails when run **as root** (`os.access(W_OK)` is true for root even on a 0444
  file). Passes as a normal user. Skip the permission assertion when `os.geteuid() == 0`.

## D. Agreed with Member 2's validator (Contract 1 v1.1)
`slope` and `intercept` may be `"per_slice"`; extra keys allowed; rotation up to 1 degree allowed, shear and larger rejected;
no-air minimum HU is a warning (cropped CT), raw pixel values (no negative values) are still rejected.

## E. Questions
1. Is a zip with extra files (`centerlines.json`, `*_collision.glb`) officially allowed? (It works today.)
2. For public NIfTI datasets, will you convert to `processed/`, or may Member 2 use `tools/nifti_to_processed.py`
   (reorients to RAS with no resampling, validates against Contract 1)?
