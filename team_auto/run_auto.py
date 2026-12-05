import argparse, json, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from surgitwin_auto.auto import run_auto

ap = argparse.ArgumentParser(description="CT DICOM folder -> patient-specific 3D model package")
ap.add_argument("dicom_dir", nargs="?", default=None, help="folder of DICOM files (omit when using --nifti)")
ap.add_argument("--nifti", default=None, help="a CT that is already a .nii/.nii.gz (e.g. KiTS23 imaging.nii.gz)")
ap.add_argument("--hu-offset", type=float, default=0.0, help="added to NIfTI values (e.g. -1024 if stored shifted)")
ap.add_argument("--contrast", default=None, help="non_contrast | arterial | portal_venous ... (informational)")
ap.add_argument("--stone-hu", type=float, default=200.0, help="stone brightness threshold; use ~400 on contrast scans")
ap.add_argument("--no-stones", action="store_true", help="skip stone detection (e.g. contrast-enhanced scans)")
ap.add_argument("--patient-id", required=True)
ap.add_argument("--study-id", required=True)
ap.add_argument("--out", default="studies")
ap.add_argument("--method", default="totalsegmentator", help="totalsegmentator | folder:<dir with kidney_left/right.nii.gz>")
ap.add_argument("--device", default="gpu", help="gpu | cpu")
ap.add_argument("--full-res", action="store_true", help="use the full-resolution model (needs more GPU memory)")
ap.add_argument("--kidney-scale", type=float, default=1.0)
ap.add_argument("--totalseg-exe", default=None)
ap.add_argument("--synthetic", action="store_true")
a = ap.parse_args()
if not a.dicom_dir and not a.nifti:
    ap.error("give a DICOM folder or --nifti <file>")
r = run_auto(a.dicom_dir, a.out, a.patient_id, a.study_id, method=a.method, fast=not a.full_res, device=a.device,
             kidney_scale=a.kidney_scale, totalseg_exe=a.totalseg_exe, is_synthetic=a.synthetic,
             nifti=a.nifti, hu_offset=a.hu_offset, contrast=a.contrast, stone_hu=a.stone_hu, detect_stones=not a.no_stones,
             on_status=lambda s, m: print(f"[{s}] {m}"))
print(json.dumps({k: r[k] for k in r if k != "stages"}, indent=2, default=str))
sys.exit(0 if r["status"] == "modelled" else 1)
