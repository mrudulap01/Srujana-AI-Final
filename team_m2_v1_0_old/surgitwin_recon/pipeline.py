"""End-to-end Member 2 pipeline: CT + kidney masks -> stones -> meshes -> GLB package + metadata.json.

Usage (from repo root):
  python -m surgitwin_recon.pipeline --case test_data/synthetic_case_001 --out patient_model_TEST
  python -m surgitwin_recon.pipeline --case studies/STUDY-001/processed \
        --kidney-masks totalseg_out/ --out patient_model     # real data, TotalSegmentator masks
"""
import argparse
import datetime
import json
import os

import nibabel as nib
import numpy as np

from . import ct_validation, evaluate, export, meshing, stones as stone_mod, stone_props

SCHEMA_VERSION = "1.0"


def _load_mask(path, ref_img):
    img = nib.load(path)
    if img.shape[:3] != ref_img.shape[:3] or not np.allclose(img.affine, ref_img.affine, atol=1e-3):
        raise ValueError(f"{path}: geometry differs from CT (shape/affine). Resample masks to the CT first.")
    return np.asanyarray(img.dataobj) > 0


def run(case_dir, out_dir, kidney_mask_dir=None, hu_threshold=200.0, min_stone_mm3=4.0,
        kidney_scale=1.0, kidney_method="TotalSegmentator", kidney_provenance="ai_generated",
        detect_stones=True, max_bright_fraction=0.02):
    """kidney_scale != 1 scales each kidney about its own centroid and moves its stones with it
    (stone SIZE and shape stay as measured). The package is then flagged as modified, not patient-true."""
    if not (0.2 <= kidney_scale <= 5.0):
        raise ValueError("kidney_scale must be between 0.2 and 5.0")
    problems, _ = ct_validation.validate(case_dir)
    if problems:
        raise ValueError("CT input failed contract checks: " + "; ".join(problems))
    meta = json.load(open(os.path.join(case_dir, "ct_metadata.json")))
    ct_img = nib.load(os.path.join(case_dir, meta["volume_file"]))
    ct = np.asanyarray(ct_img.dataobj).astype(np.float32)
    affine = ct_img.affine
    spacing = np.array(ct_img.header.get_zooms()[:3], dtype=float)
    synthetic = bool(meta.get("is_synthetic", False))

    # ---- kidney masks -------------------------------------------------------------------
    gt_dir = os.path.join(case_dir, "gt")
    if kidney_mask_dir is None:
        if not synthetic:
            raise ValueError("Real data needs --kidney-masks (e.g. TotalSegmentator output).")
        kidney_mask_dir, k_prov, k_method = gt_dir, "synthetic_ground_truth", "generator_ground_truth_standin"
    else:
        k_prov, k_method = kidney_provenance, kidney_method
    kidneys = {k: _load_mask(os.path.join(kidney_mask_dir, f"{k}.nii.gz"), ct_img)
               for k in ("kidney_right", "kidney_left")}

    # ---- stones (threshold baseline) ---------------------------------------------------------
    stone_status = dict(status="ran", hu_threshold=hu_threshold)
    kid_union = kidneys["kidney_right"] | kidneys["kidney_left"]
    k_median = float(np.median(ct[kid_union])) if kid_union.any() else 0.0
    stone_status["kidney_median_hu"] = round(k_median, 1)
    # Un-enhanced kidney tissue is ~30-40 HU. A much brighter median means contrast agent: with a low threshold the
    # enhanced kidney itself (plus noise) would be mislabelled as hundreds of 'stones'.
    min_safe = k_median + 150.0
    if not detect_stones:
        stone_status["status"] = "disabled_by_user"
    elif k_median > 100.0 and hu_threshold < min_safe:
        stone_status["status"] = "skipped_contrast_suspected"
        stone_status["suggested_stone_hu"] = int(np.ceil(min_safe / 50.0) * 50)
    if stone_status["status"] != "ran":
        labels, stones = np.zeros(ct.shape, dtype=np.int32), []
    else:
        labels, stones = stone_mod.segment_stones(ct, kidneys, spacing, hu_threshold, min_stone_mm3)
        if len(stones) > 25:      # a real kidney has a handful of stones; dozens means noise/contrast
            stone_status.update(status="skipped_too_many_candidates", candidates=len(stones))
            labels, stones = np.zeros(ct.shape, dtype=np.int32), []

    # ---- meshes ---------------------------------------------------------------------------
    os.makedirs(out_dir, exist_ok=True)
    structures, meshes, pivots, scene_items = [], {}, {}, []

    def add(sid, stype, side, mask, provenance, seg, target_mm, sigma_mm, max_faces, extra_meas, validation, rgba=None):
        raw = meshing.mask_to_mesh(mask, affine, target_mm=target_mm, sigma_mm=sigma_mm)
        opt = meshing.optimise_mesh(raw, taubin_iters=10 if stype == "kidney" else 5, max_faces=max_faces)
        if kidney_scale != 1.0:
            if stype == "kidney":
                pivots[sid] = opt.center_mass.copy()
                opt.vertices = pivots[sid] + kidney_scale * (opt.vertices - pivots[sid])
            elif stype == "stone":
                piv = pivots[extra_meas["parent_kidney"]]
                c = opt.vertices.mean(axis=0)
                opt.vertices = opt.vertices + (piv + kidney_scale * (c - piv) - c)  # move only, size unchanged
        export.write_glb(opt, sid, stype, os.path.join(out_dir, f"{sid}.glb"), rgba=rgba)
        rep = meshing.mesh_report(opt)
        rep["smoothing"] = f"gaussian(sigma={sigma_mm}mm) + taubin"
        rep["decimation_ratio"] = round(len(opt.faces) / max(len(raw.faces), 1), 4)
        meas = export.measurements(opt, extra_meas)
        meas["mask_volume_mm3"] = round(float(mask.sum() * np.prod(spacing)), 3)
        structures.append(dict(
            id=sid, type=stype, side=side, file=f"{sid}.glb", provenance=provenance,
            patient_specific=not synthetic, validated=validation is not None, segmentation=seg,
            measurements=meas, mesh_stats=rep, validation=validation))
        meshes[sid] = opt
        scene_items.append((opt, sid, stype, rgba))

    for k in ("kidney_right", "kidney_left"):
        add(k, "kidney", k.split("_")[1], kidneys[k], k_prov,
            dict(method=k_method, tool_version="n/a" if synthetic else "see run log"),
            1.0, 1.0, 20000, None, None)

    gt_labels = None
    if synthetic and os.path.isfile(os.path.join(gt_dir, "stones_labels.nii.gz")):
        gt_labels = np.asanyarray(nib.load(os.path.join(gt_dir, "stones_labels.nii.gz")).dataobj)
        match = evaluate.match_instances(labels, gt_labels)

    for s in stones:
        validation = None
        if gt_labels is not None and match.get(s["label"]):
            ref = gt_labels == match[s["label"]]
            validation = dict(reference="synthetic_ground_truth", **evaluate.full_metrics(labels == s["label"], ref, spacing),
                              note="Code-correctness check on synthetic data only. Not clinical accuracy.")
        side = s["parent_kidney"].split("_")[1]
        vol_mm3 = float((labels == s["label"]).sum() * np.prod(spacing))
        props = stone_props.estimate(vol_mm3, s["mean_hu"], s["max_hu"], meta.get("scan", {}).get("contrast_phase"))
        rgba = props.pop("_rgba")
        add(s["id"], "stone", side, labels == s["label"], "threshold_derived",
            dict(method="HU threshold + connected components",
                 parameters=dict(hu_threshold=hu_threshold, min_volume_mm3=min_stone_mm3, connectivity=26)),
            0.4, 0.4, 3000,
            dict(mean_hu=round(s["mean_hu"], 1), max_hu=round(s["max_hu"], 1), parent_kidney=s["parent_kidney"],
                 estimates=props),
            validation, rgba=rgba)

    export.write_combined_glb(scene_items, os.path.join(out_dir, "patient_model_combined.glb"))

    # ---- metadata.json ----------------------------------------------------------------------
    all_pts = np.vstack([m.vertices for m in meshes.values()])
    centre_mm = (all_pts.min(0) + all_pts.max(0)) / 2
    limitations = [
        "Kidney and stone meshes do not provide a continuous, navigable urinary lumen.",
        "Stone segmentation is a threshold baseline; contrast in the collecting system can be mislabelled as stone.",
        "Segmentation metrics are agreement with a reference annotation, not clinical accuracy.",
    ]
    limitations.append("Stone composition, density, mass and colour are ESTIMATES inferred from CT brightness; "
                       "a CT cannot measure true colour or weight (see stone estimates in each stone's measurements).")
    if stone_status["status"] == "skipped_contrast_suspected":
        limitations.insert(0, f"STONE DETECTION SKIPPED: median kidney brightness is {stone_status['kidney_median_hu']} HU "
                              f"(un-enhanced kidney is ~30-40), so this looks contrast-enhanced and a {hu_threshold} HU threshold "
                              f"would mislabel kidney tissue as stone. Retry with a threshold of about "
                              f"{stone_status['suggested_stone_hu']} HU or higher, and check the result by eye.")
    if stone_status["status"] == "skipped_too_many_candidates":
        limitations.insert(0, f"STONE DETECTION SKIPPED: {stone_status['candidates']} candidate stones found, which is implausible "
                              "(image noise or contrast). Raise the stone HU threshold.")
    if kidney_scale != 1.0:
        limitations.insert(0, f"MODIFIED MODEL: kidneys scaled x{kidney_scale} (stones moved with them, stone size unchanged). "
                              "Not true patient anatomy.")
    if synthetic:
        limitations.insert(0, "SYNTHETIC TEST DATA. Kidney masks are the generator's ground truth, not an AI result.")
    package = dict(
        schema_version=SCHEMA_VERSION, is_synthetic=synthetic,
        patient_id=meta["patient_id"], study_id=meta["study_id"],
        created_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
        produced_by="surgitwin_recon.pipeline (Member 2)",
        source_ct=dict(volume_file=meta["volume_file"], voxel_spacing_mm=[float(x) for x in spacing],
                       shape_voxels=[int(x) for x in ct_img.shape[:3]],
                       contrast_phase=meta.get("scan", {}).get("contrast_phase", "unknown")),
        coordinate_system=dict(
            source="NIfTI RAS+ mm",
            glb_axes="right-handed glTF: +X patient LEFT, +Y superior (up), +Z anterior (patient faces +Z)",
            unity_axes_after_gltfast="left-handed Unity (glTFast >= 4.0, which inverts X on import): +X patient right, +Y superior (up), +Z anterior",
            units="metres",
            glb_vertex_formula="glb = (-x_R, z_S, y_A) * 0.001 ; unity = (x_R, z_S, y_A) * 0.001",
            importer_requirement="Unity glTFast >= 4.0 (older versions invert Z instead and would rotate the model 180 deg about Y)",
            model_centroid_m=[round(float(x), 6) for x in export.ras_mm_to_unity_m(centre_mm[None, :])[0]]),
        structures=structures,
        modifications=dict(kidney_scale=kidney_scale),
        combined_file="patient_model_combined.glb",
        stone_detection=stone_status,
        not_available=[
            dict(type="ureter", reason="Not generated: urinary-structure segmentation (Module 4) not implemented yet."),
            dict(type="renal_pelvis", reason="Not generated: urinary-structure segmentation (Module 4) not implemented yet."),
            dict(type="calyx", reason="Not generated: urinary-structure segmentation (Module 4) not implemented yet."),
        ],
        limitations=limitations)
    if synthetic:
        package["data_warning"] = "SYNTHETIC TEST DATA - not a patient scan"
    with open(os.path.join(out_dir, "metadata.json"), "w") as f:
        json.dump(package, f, indent=2)
    return package


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--case", default="test_data/synthetic_case_001")
    ap.add_argument("--out", default="patient_model_TEST")
    ap.add_argument("--kidney-masks", default=None)
    ap.add_argument("--hu-threshold", type=float, default=200.0)
    ap.add_argument("--no-stones", action="store_true")
    a = ap.parse_args()
    pkg = run(a.case, a.out, a.kidney_masks, a.hu_threshold, detect_stones=not a.no_stones)
    print(f"Wrote {len(pkg['structures'])} structures to {a.out}")
    for s in pkg["structures"]:
        m, st = s["measurements"], s["mesh_stats"]
        print(f"  {s['id']:13s} {s['side']:5s} vol={m['volume_mm3']:9.1f} mm3  faces={st['faces']:6d} "
              f"watertight={st['watertight']}  prov={s['provenance']}")


if __name__ == "__main__":
    main()
