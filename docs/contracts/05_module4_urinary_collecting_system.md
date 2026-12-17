# Module 4: ureter, renal pelvis and calyces

**What exists:** a *classical* extractor for **contrast-filled** collecting systems (excretory-phase CT), plus a visibility gate.
It is **not** a trained model and has **not** been validated on a real excretory CT.

## Method (`surgitwin_recon/urinary.py`)
HU threshold (default 250) -> keep components that touch the kidneys (bone excluded by a mask) -> 1 mm isotropic grid ->
3D skeleton -> tree (minimum spanning tree) with spur pruning -> **hub** = widest lumen inside the kidney ->
**ureter** = longest branch leaving the kidney, **calyces** = branches ending inside it -> smoothed centerline with the lumen
radius (maximum inscribed sphere). Output is `centerlines.json` with provenance `threshold_derived`.

## The visibility gate (the important part)
`assess_visibility` refuses to produce anatomy unless a connected, tube-like, contrast-density structure with enough volume lies
near the kidneys. When it refuses, the package records `not_visible_in_scan` (never an invented structure). Generic placeholder
anatomy is added only if you explicitly ask for it (`--generic-centerlines`), labelled `generic_supplement`.

## Evidence
| Test | Result |
|---|---|
| Real non-contrast CT (public TotalSegmentator sample) | **not visible**, no centerlines produced |
| Synthetic non-contrast case, two big stones (about 560 mm3) | not visible (volume alone would have fooled it: the extent test needs ONE connected tube) |
| Synthetic excretory case, right side | hub error 0.9 mm, ureter mean distance 0.53 mm, all 3 calyces found (tip error 0.7 mm or less) |
| Synthetic excretory case, left side | hub error 1.1 mm, ureter mean distance 0.52 mm, **2 of 3 calyces**: the third holds a stone 6.6 mm from the hub, merges into the pelvis and is lost |
| Stones inside contrast | stone threshold raised above the contrast level (median + 150 HU), every stone marked low confidence, limitation recorded; stone volumes stay within 25% of truth (they were wrong by >10x before this guard) |

The synthetic tests prove the code works. **Real excretory CT is harder**: contrast is patchy and uneven, mixes with bowel and
bladder, touches bone, and stones are not distinguishable from contrast by HU alone.

## Known limits
* The hub is the widest lumen in the kidney: wrong in hydronephrosis or with a very large stone.
* A stone close to the hub merges with the pelvis and its calyx can disappear (shown above).
* The ureter ends where contrast ends, not necessarily at the bladder. Both ureters can merge in the bladder; sides are separated
  geodesically from each hub.
* Non-contrast CT: the collecting system is mostly invisible. Expect `not_visible_in_scan` and use Slicer curves
  (`tools/build_centerlines.py`) with `generic_ranges_mm` for the stretches you can infer.
* Review every result over the CT in 3D Slicer (`tools/centerlines_to_slicer.py`).

Run: `python -m surgitwin_recon.pipeline --case <processed> --kidney-masks <ai masks> --segment-urinary --bone-mask <bones.nii.gz> --out <dir>`
(bone mask e.g. from TotalSegmentator vertebrae/pelvis labels).
