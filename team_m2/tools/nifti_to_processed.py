#!/usr/bin/env python3
"""NIfTI CT (public dataset) -> processed/ folder in Contract 1 format.
  python tools/nifti_to_processed.py --in ct.nii.gz --out studies/STUDY-X/processed --patient-id ST-P010 --study-id STUDY-X
"""
import argparse, os, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from surgitwin_recon.nifti_import import nifti_to_processed

ap = argparse.ArgumentParser()
ap.add_argument("--in", dest="src", required=True); ap.add_argument("--out", required=True)
ap.add_argument("--patient-id", required=True); ap.add_argument("--study-id", required=True)
ap.add_argument("--contrast-phase", default="unknown"); ap.add_argument("--note", default="")
a = ap.parse_args()
meta, problems, warnings = nifti_to_processed(a.src, a.out, a.patient_id, a.study_id, a.contrast_phase, False, a.note)
for w in warnings: print("WARN :", w)
for p in problems: print("FAIL :", p)
print("RESULT:", "PASS" if not problems else "FAIL", "| reoriented from", meta["preprocessing"]["reoriented_from"], "-> RAS")
sys.exit(1 if problems else 0)
