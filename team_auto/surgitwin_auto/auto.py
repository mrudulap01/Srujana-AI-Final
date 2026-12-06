"""One call: DICOM folder -> CT volume -> kidney masks -> stones -> meshes -> validated patient_model package (+zip).

  python run_auto.py <dicom_folder> --patient-id ST-P001 --study-id STUDY-001 --out studies [--kidney-scale 1.0]
"""
import inspect
import json
import os
import shutil
import sys
import time
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
for sub in ("team_m1", "team_m2", "m1", "m2"):
    p = os.path.join(ROOT, sub)
    if os.path.isdir(p) and p not in sys.path:
        sys.path.insert(0, p)

from surgitwin_ct.pipeline import process_study          # noqa: E402  (Member 1)
from surgitwin_recon import pipeline as recon            # noqa: E402  (Member 2)

from .nifti_import import NiftiImportError, import_nifti  # noqa: E402
from .segment import SegmentationError, run_segmentation  # noqa: E402


def run_auto(dicom_dir, out_root, patient_id, study_id, *, method="totalsegmentator", fast=True, device="gpu",
             kidney_scale=1.0, on_status=None, is_synthetic=False, totalseg_exe=None, nifti=None, hu_offset=0.0,
             contrast=None, stone_hu=200.0, detect_stones=True):
    """Returns dict with status processed|validation_failed|failed|segmentation_failed|modelled and file paths."""
    say = on_status or (lambda s, m: None)
    t0 = time.time()
    study_root = os.path.join(out_root, study_id)
    res = {"study_id": study_id, "stages": {}}

    if nifti:
        try:
            r1 = import_nifti(nifti, study_root, patient_id, study_id, hu_offset=hu_offset, contrast=contrast)
        except NiftiImportError as e:
            r1 = {"status": "validation_failed", "error_code": "nifti_import", "message": str(e)}
    else:
        r1 = process_study(dicom_dir, study_root, patient_id, study_id, is_synthetic=is_synthetic, on_status=say)
    res["stages"]["ct_processing"] = {k: r1.get(k) for k in ("status", "error_code", "message", "shape", "spacing_mm", "warnings")}
    if r1["status"] != "processed":
        res.update(status=r1["status"], message=r1.get("message"))
        return _finish(res, study_root, t0)
    res.update(build_model(study_root, method=method, fast=fast, device=device, kidney_scale=kidney_scale,
                           on_status=say, totalseg_exe=totalseg_exe,
                           stone_hu=stone_hu, detect_stones=detect_stones))
    res["stages"].update(res.pop("stages_model"))
    return _finish(res, study_root, t0)


def build_model(study_root, *, method="totalsegmentator", fast=True, device="gpu", kidney_scale=1.0,
                on_status=None, totalseg_exe=None, stone_hu=200.0, detect_stones=True):
    """Stage 2+3 on an already-processed study (study_root/processed exists): segmentation -> stones -> meshes -> zip.
    Never raises for data problems. Returns {'status','message','stages_model',...}."""
    say = on_status or (lambda s, m: None)
    res = {"stages_model": {}}
    processed = os.path.join(study_root, "processed")
    say("segmenting", "finding kidneys")
    try:
        seg = run_segmentation(os.path.join(processed, "ct_volume.nii.gz"), os.path.join(study_root, "segmentation"),
                               method=method, fast=fast, device=device, exe=totalseg_exe)
    except SegmentationError as e:
        res["stages_model"]["segmentation"] = {"status": "failed", "message": str(e)}
        res.update(status="segmentation_failed", message=str(e))
        return res
    res["stages_model"]["segmentation"] = {"status": "ok", **seg}

    say("modelling", "finding stones and building 3D meshes")
    pkg_dir = os.path.join(study_root, "model", "patient_model")
    shutil.rmtree(pkg_dir, ignore_errors=True)
    is_ts = method == "totalsegmentator"
    try:
        run_params = inspect.signature(recon.run).parameters
        kwargs = {
            "kidney_mask_dir": os.path.join(study_root, "segmentation"),
            "hu_threshold": stone_hu if detect_stones else 1e9,
        }
        if "kidney_scale" in run_params:
            kwargs["kidney_scale"] = kidney_scale
        if "detect_stones" in run_params:
            kwargs["detect_stones"] = detect_stones
            kwargs["hu_threshold"] = stone_hu
        if "kidney_method" in run_params:
            kwargs["kidney_method"] = "TotalSegmentator" if is_ts else seg["method"]
        if "kidney_provenance" in run_params:
            kwargs["kidney_provenance"] = "ai_generated" if is_ts else "manually_corrected"
        pkg = recon.run(processed, pkg_dir, **kwargs)
    except Exception as e:
        res["stages_model"]["reconstruction"] = {"status": "failed", "message": f"{type(e).__name__}: {e}"}
        res.update(status="reconstruction_failed", message=str(e))
        return res

    zip_path = os.path.join(study_root, "model", "patient_model.zip")
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
        for f in sorted(os.listdir(pkg_dir)):
            z.write(os.path.join(pkg_dir, f), f)
    res["stages_model"]["reconstruction"] = {"status": "ok", "structures": [s["id"] for s in pkg["structures"]]}
    res.update(status="modelled", package_dir=pkg_dir, package_zip=zip_path,
               stones=[{"id": s["id"], "side": s["side"], "volume_mm3": s["measurements"]["volume_mm3"],
                        "max_diameter_mm": s["measurements"]["max_diameter_mm"],
                        "centroid_mm": s["measurements"]["centroid_mm"],
                        "composition_estimate": (s["measurements"].get("estimates") or {}).get("composition_estimate"),
                        "estimated_mass_mg": (s["measurements"].get("estimates") or {}).get("estimated_mass_mg")}
                       for s in pkg["structures"] if s["type"] == "stone"])
    return res




def _finish(res, study_root, t0):
    res["seconds"] = round(time.time() - t0, 1)
    os.makedirs(study_root, exist_ok=True)
    with open(os.path.join(study_root, "auto_report.json"), "w") as f:
        json.dump(res, f, indent=2, default=str)
    return res
