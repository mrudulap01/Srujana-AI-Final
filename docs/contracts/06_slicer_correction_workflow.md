# Module 5: correcting segmentations in 3D Slicer

**Status.** The *ingest, comparison and provenance* half is implemented and tested (`tools/apply_corrections.py`,
`surgitwin_recon/corrections.py`, pipeline options). The *Slicer GUI work* is a human task, and the two helper scripts in
`tools/slicer/` were written **without access to Slicer and are untested**: use the manual steps below if a script fails.
Tests used a **simulated** edit (a dilated mask), not a real expert correction.

## Steps
1. Make the AI masks: `python tools/segment_kidneys.py --ct <processed>/ct_volume.nii.gz --out totalseg_out`.
2. Open 3D Slicer. Load the CT (`ct_volume.nii.gz`). **Do not apply any transform to it.**
3. Load the masks as a segmentation with these exact segment names: `kidney_left`, `kidney_right`, and one segment per stone
   `stone_01`, `stone_02`, ... (`tools/slicer/load_for_correction.py`, or Segmentations module > import labelmap, then rename).
4. **Segment Editor**, source volume = the CT. Inspect and correct on **axial, coronal and sagittal** views (all three).
   Useful effects: Threshold (stones: seed then a local threshold at about half the stone's peak HU), Paint/Erase, Scissors,
   Islands, Smoothing. Set Masking so segments do not overlap. Remove vessel calcifications and anything outside the kidney.
   Ambiguous calcifications: put them in a segment named `uncertain_calcification` (it is never exported as a stone).
5. Export every segment as a binary NIfTI **with the CT as reference volume** (`tools/slicer/export_segments_for_pipeline.py`, or
   right-click the segmentation > Export to files > NIfTI, one file per segment) into `corrected_masks/<segment name>.nii.gz`.
6. Compare with the AI masks and record provenance:
   `python tools/apply_corrections.py --ct <ct> --ai totalseg_out --corrected corrected_masks --annotator "Your Name" --tool "3D Slicer 5.x" --reviewed-unchanged kidney_right --out corrections_manifest.json`
7. Build the package from the corrected data:
   `python -m surgitwin_recon.pipeline --case <processed> --kidney-masks totalseg_out --corrected-masks corrected_masks --corrections-manifest corrections_manifest.json [--corrected-stones corrected_masks/stones.nii.gz] --out patient_model`

## Provenance rules (enforced by code)
* A structure is `manually_corrected` **only if its voxels differ** from the AI mask. Unchanged AI output stays `ai_generated`,
  even if you looked at it; say so with `--reviewed-unchanged` (recorded, not relabelled).
* Corrected masks without a manifest (annotator, tool, date, what changed) are refused.
* Masks exported on the wrong grid (shape or affine different from the CT) are refused with an explanation.
* A corrected **stone** label map replaces the threshold baseline. Stones outside the kidney (ureteral) are kept and marked
  `location: extrarenal`. The package records how many baseline stones the expert kept, removed and added.
* Metadata records annotator, tool, protocol version, date, voxels added and removed, volume change and Dice against the AI mask.

## Quality control
A second reader should correct a sample of cases; compare readers with `tools/evaluate_segmentation.py --reference-kind human_annotation`.
Dice between readers (inter-rater agreement) is the ceiling for what any model can claim.
