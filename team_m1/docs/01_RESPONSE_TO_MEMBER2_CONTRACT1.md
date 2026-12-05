# Member 1 → Member 2: response to Contract 1 (CT volume), v1.0

**Status: ACCEPTED with 4 small amendments.** Everything you asked for is what `surgitwin_ct` produces.

Delivery per study: `studies/<STUDY_ID>/processed/ct_volume.nii.gz` + `ct_metadata.json` (+ optional separate files).

| Your requirement | Member 1 implementation |
|---|---|
| HU, slope/intercept applied | `hu.to_hu`, per-slice rescale supported, original pixels never modified |
| int16 (or float32) | int16 when rescale is integral, else float32 |
| RAS+, mm, affine in sform **and** qform (code 1) | `geometry.build_affine_ras` → lossless `reorient_to_ras`; `export.write_nifti` |
| Slice order by position along normal | `geometry.sort_by_position` (InstanceNumber ignored; tested with shuffled files) |
| Gantry tilt corrected or rejected | corrected by resampling when > 0.5° (`gantry_tilt_corrected: true`); rejected if > 30° |
| No narrow windowing / no 0–1 normalisation | primary file is never windowed. Windowed copy = `ct_volume_windowed.nii.gz` |
| Denoising optional + flagged, keep un-denoised | primary is always un-denoised; `ct_volume_denoised.nii.gz` only on request |
| Clip no tighter than [−1024, 3071] | clip is exactly [−1024, 3071], recorded in `preprocessing.clipped_range_hu` |
| `scan.contrast_phase` | conservative: `non_contrast` only if the series description says so, otherwise `unknown` |

## Amendments (please confirm)
1. `hu_rescale.slope/intercept` may be the string `"per_slice"` when the scanner varied them.
2. `preprocessing` may carry extra keys (`clipped_range_hu`); `ct_metadata.json` may carry `processing_notes` (tilt, oblique, padding counts). Ignore unknown keys.
3. Oblique acquisitions (> 1°) are resampled to an axis-aligned grid (linear interpolation, air-filled borders) so the affine is always diagonal; `preprocessing.resampled = true`.
4. Slices thicker than 5 mm still get processed but with a warning (coarse for small stones). Isotropic resampling is **off by default**; ask for it (`--isotropic-mm`) if your meshing needs it.

## Things I need from you
- Your `ct_metadata.json` was missing from the zip – I generated one for your synthetic volume (`examples/STUDY-SYN-001/processed/`). Please re-run `make_synthetic_case.py` or use mine.
- Tell me the preferred isotropic spacing for TotalSegmentator (it resamples to 1.5 mm internally, so native is probably fine).
- Real-patient dataset choice and its licence (I will pseudonymise IDs; PatientName/BirthDate are never copied into metadata).
