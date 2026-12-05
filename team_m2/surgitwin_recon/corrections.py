"""Module 5 support: ingest masks corrected in 3D Slicer and keep an honest provenance trail.

The expert edits AI masks in Slicer and exports one binary NIfTI per structure on the CT grid. This module
compares each corrected mask with the AI mask it started from and records WHAT CHANGED. A structure is
`manually_corrected` only if its voxels actually differ; otherwise it stays `ai_generated`, so unchanged AI output is
never relabelled as expert-reviewed. (Whether a human reviewed an unchanged mask is declared separately in the
manifest as `reviewed_unchanged`.)
"""
import datetime
import json
import os

import nibabel as nib
import numpy as np

from . import evaluate


def _load(path, ct):
    img = nib.load(path)
    if img.shape[:3] != ct.shape[:3] or not np.allclose(img.affine, ct.affine, atol=1e-3):
        raise ValueError(f"{os.path.basename(path)}: geometry differs from the CT. In Slicer export with the CT volume as the "
                         "reference volume (shape and affine must match).")
    return np.asanyarray(img.dataobj) > 0


def compare(ct_path, ai_dir, corrected_dir, structures):
    ct = nib.load(ct_path)
    sp = [float(z) for z in ct.header.get_zooms()[:3]]
    vox = float(np.prod(sp))
    out = {}
    for s in structures:
        ai = _load(os.path.join(ai_dir, f"{s}.nii.gz"), ct)
        co = _load(os.path.join(corrected_dir, f"{s}.nii.gz"), ct)
        added, removed = int((co & ~ai).sum()), int((~co & ai).sum())
        m = evaluate.full_metrics(co, ai, sp)
        out[s] = dict(changed=bool(added or removed), voxels_added=added, voxels_removed=removed,
                      volume_ai_mm3=round(float(ai.sum()) * vox, 1), volume_corrected_mm3=round(float(co.sum()) * vox, 1),
                      volume_change_pct=round(100 * (co.sum() / max(ai.sum(), 1) - 1), 2),
                      dice_corrected_vs_ai=m["dice"], hausdorff_max_mm=m["hausdorff_max_mm"],
                      provenance="manually_corrected" if (added or removed) else "ai_generated")
    return out


def write_manifest(path, stats, annotator, tool="3D Slicer (version not recorded)", protocol_version="1.0",
                   reviewed_unchanged=(), notes=""):
    man = dict(schema_version="1.0", annotator=annotator, tool=tool, protocol_version=protocol_version,
               date_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
               reviewed_unchanged=list(reviewed_unchanged), notes=notes, structures=stats)
    with open(path, "w") as f:
        json.dump(man, f, indent=2)
    return man
