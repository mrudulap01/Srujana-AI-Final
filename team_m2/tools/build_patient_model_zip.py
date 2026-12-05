#!/usr/bin/env python3
"""
Build patient_model.zip (metadata.json + bare .glb files at the zip root) for POST /api/models.

Real study (kidney masks from TotalSegmentator):
  python tools/build_patient_model_zip.py --case studies/STUDY-001/processed \
         --kidney-masks totalseg_out/ --out patient_model.zip

Synthetic sample (IDs are read from the case's ct_metadata.json so they match the study):
  python tools/build_patient_model_zip.py --case examples/STUDY-SYN-001/processed \
         --gt-dir test_data/synthetic_case_001/gt --synthetic --out patient_model.zip

--patient-id / --study-id override the IDs inside the zip if they differ from ct_metadata.json.
Default zip contains ONLY metadata.json and *.glb. Add --with-centerlines to include centerlines.json.
"""
import argparse, json, os, sys, zipfile
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from surgitwin_recon.package import build_package  # noqa: E402

ap = argparse.ArgumentParser()
ap.add_argument("--case", required=True, help="processed/ folder with ct_volume.nii.gz + ct_metadata.json")
ap.add_argument("--out", default="patient_model.zip")
ap.add_argument("--kidney-masks", default=None)
ap.add_argument("--gt-dir", default=None, help="synthetic ground truth folder (kidney masks + stones_labels)")
ap.add_argument("--synthetic", action="store_true", help="force is_synthetic=true (sample/test data)")
ap.add_argument("--patient-id", default=None)
ap.add_argument("--study-id", default=None)
ap.add_argument("--with-centerlines", action="store_true")
ap.add_argument("--with-collision", action="store_true", help="include <id>_collision.glb physics proxies (ask Member 1 first)")
ap.add_argument("--segment-urinary", action="store_true", help="Module 4 (needs --with-centerlines)")
ap.add_argument("--bone-mask", default=None)
a = ap.parse_args()
meta = build_package(a.case, a.out, a.kidney_masks, a.patient_id, a.study_id, a.with_centerlines,
                     True if a.synthetic else None, a.gt_dir,
                     segment_urinary=a.segment_urinary, bone_mask=a.bone_mask, with_collision=a.with_collision)
print(f"Wrote {a.out}  patient_id={meta['patient_id']}  study_id={meta['study_id']}  synthetic={meta['is_synthetic']}")
for n in zipfile.ZipFile(a.out).namelist():
    print("  ", n)
