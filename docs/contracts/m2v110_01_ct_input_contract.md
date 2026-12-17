# Contract 1: CT volume (Member 1 → Member 2)

**Status:** PROPOSED by Member 2. Member 1 to confirm or amend. Version 1.0.

Member 2's code reads **only** these two files. It never depends on how Member 1 produced them.

```
studies/<STUDY_ID>/processed/
├── ct_volume.nii.gz      # the CT, in Hounsfield Units
└── ct_metadata.json      # geometry + provenance
```

## 1. `ct_volume.nii.gz`

| Requirement | Value |
|---|---|
| Intensity unit | **Hounsfield Units**, already rescaled (slope/intercept applied) |
| Data type | `int16` (or `float32` if resampled/denoised) |
| Orientation | **RAS+** (+x = patient right, +y = anterior, +z = superior). Reorient before export. |
| Spatial unit | millimetres |
| Geometry | Full 4×4 affine written to **both** sform and qform (code = 1). Spacing, direction and origin must be in the header. |
| Slice order | Sorted by position along the slice normal (not by InstanceNumber alone) |
| Gantry tilt | Must be corrected, or the study rejected with a clear status |
| Preprocessing | **Do not window/clip to a narrow range.** Stones need HU up to ~1500+. Clip no tighter than [-1024, 3071]. Normalisation to 0–1 must NOT be applied to this file. |
| Denoising | Optional; if applied, flag it in metadata. Keep the un-denoised volume available too. |

If Member 1 wants to supply a normalised or windowed copy for other uses, ship it as a **separate file** (`ct_volume_windowed.nii.gz`).

## 2. `ct_metadata.json`

```json
{
  "schema_version": "1.0",
  "is_synthetic": false,
  "patient_id": "ST-P001",
  "study_id": "STUDY-001",
  "series_instance_uid": "1.2.840...",
  "volume_file": "ct_volume.nii.gz",
  "shape_voxels": [512, 512, 300],
  "voxel_spacing_mm": [0.78, 0.78, 1.0],
  "orientation_code": "RAS",
  "origin_mm": [-199.6, -310.2, -120.0],
  "affine_ras": [[0.78,0,0,-199.6],[0,0.78,0,-310.2],[0,0,1.0,-120.0],[0,0,0,1]],
  "intensity_unit": "HU",
  "hu_rescale": {"slope": 1.0, "intercept": -1024.0, "applied": true},
  "dtype": "int16",
  "preprocessing": {"denoised": false, "resampled": false, "windowed": false},
  "scan": {"date": "2026-10-20", "contrast_phase": "non_contrast", "slice_thickness_mm": 1.0},
  "created_utc": "2026-11-02T09:00:00+00:00",
  "produced_by": "member1_ct_pipeline vX.Y"
}
```

`scan.contrast_phase` ∈ `non_contrast | arterial | nephrographic | excretory | unknown`.
This matters: stone detection by HU threshold works best on non-contrast CT, and excreted contrast in the collecting system can look like stone.

## 3. Checks Member 2 runs on load (reject with a clear error if any fail)

1. NIfTI affine equals `affine_ras` in the JSON (within 1e-3).
2. Orientation codes are `('R','A','S')`.
3. Spacing is isotropic or documented; all spacings > 0 and < 10 mm.
4. HU range is plausible (min ≈ -1000 for air, max ≥ 1000 when bone present).
5. No NaN/Inf values.

## 4. Request to Member 1 (send this)

> Please deliver the processed volume as `ct_volume.nii.gz` + `ct_metadata.json` exactly as in `01_ct_input_contract.md`.
> Key points: HU units, RAS+ orientation in mm, no narrow windowing, full affine in the header.
> Until your real output exists I am developing against a synthetic case in the same format
> (`test_data/synthetic_case_001/`), so you can also use it to check your exporter matches.

---

## v1.1 amendments (proposed by Member 1, accepted by Member 2 with the conditions below)

| # | Amendment | Member 2 answer | Condition |
|---|---|---|---|
| 1 | `hu_rescale.slope` may be `"per_slice"` when the scanner varied it | **Yes** | The NIfTI itself must already be in HU, and `hu_rescale.applied` must not be `false`. The same applies to `intercept`. Any other string is rejected. |
| 2 | Extra keys are allowed in `ct_metadata.json` | **Yes** | All required keys in section 2 must stay. Useful extras: `scan.slice_thickness_mm`, `scan.contrast_phase`, `scan.kernel`, scanner model. |
| 3 | Oblique scans (> 1 degree) are resampled to an axis-aligned grid | **Yes** | A delivered affine may carry up to **1 degree** of rotation (Member 1 does not resample below that) but **no shear**. Set `preprocessing.resampled: true` when resampled. The validator rejects shear and rotation above 1 degree, and warns above 0.05 degree. Member 2's meshing applies the full affine, so small rotations are placed exactly (tested: 0.000 mm error at 1 degree). Use linear interpolation for HU; do not clip. |
| 4 | Isotropic resampling is off by default | **Yes** | Keep native spacing in the main file. Do **not** downsample. The validator warns when slice spacing is above 3 mm (stones under about 5 mm become unreliable) and when voxel anisotropy exceeds 1.5. |

Unchanged: the main `ct_volume.nii.gz` is never windowed, denoised or normalised. Windowed or denoised copies are separate files that Member 2 does not read.

**Preferred voxel spacing for segmentation:** native. TotalSegmentator resamples internally, and stone detection benefits from the thinnest slices available.
