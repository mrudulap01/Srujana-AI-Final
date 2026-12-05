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

from . import centerline, ct_validation, urinary, evaluate, export, generic_collecting_system, meshing, stones as stone_mod

SCHEMA_VERSION = "1.0"


def _load_mask(path, ref_img):
    img = nib.load(path)
    if img.shape[:3] != ref_img.shape[:3] or not np.allclose(img.affine, ref_img.affine, atol=1e-3):
        raise ValueError(f"{path}: geometry differs from CT (shape/affine). Resample masks to the CT first.")
    return np.asanyarray(img.dataobj) > 0


def run(case_dir, out_dir, kidney_mask_dir=None, hu_threshold=200.0, min_stone_mm3=4.0,
        generic_centerlines=None, force_synthetic=None, gt_dir=None, segment_urinary=False, bone_mask=None,
        corrected_mask_dir=None, corrections_manifest=None, with_collision=False, corrected_stones=None):
    """force_synthetic: True/False overrides ct_metadata.is_synthetic (needed when a delivered
    metadata file does not carry the flag). gt_dir: folder with kidney_*.nii.gz (+ stones_labels.nii.gz)
    ground truth for a synthetic case; defaults to <case_dir>/gt."""
    problems, _ = ct_validation.validate(case_dir)
    if problems:
        raise ValueError("CT input failed contract checks: " + "; ".join(problems))
    meta = json.load(open(os.path.join(case_dir, "ct_metadata.json")))
    ct_img = nib.load(os.path.join(case_dir, meta["volume_file"]))
    ct = np.asanyarray(ct_img.dataobj).astype(np.float32)
    affine = ct_img.affine
    spacing = np.array(ct_img.header.get_zooms()[:3], dtype=float)
    synthetic = bool(meta.get("is_synthetic", False)) if force_synthetic is None else bool(force_synthetic)

    # ---- kidney masks -------------------------------------------------------------------
    gt_dir = gt_dir or os.path.join(case_dir, "gt")
    if kidney_mask_dir is None:
        if not synthetic:
            raise ValueError("Real data needs --kidney-masks (e.g. TotalSegmentator output).")
        kidney_mask_dir, k_prov, k_method = gt_dir, "synthetic_ground_truth", "generator_ground_truth_standin"
    else:
        k_prov, k_method = "ai_generated", "TotalSegmentator"
    k_src = {k: (k_prov, k_method) for k in ("kidney_right", "kidney_left")}
    k_corr = {}
    mask_dir_used = kidney_mask_dir
    if corrected_mask_dir:
        if not corrections_manifest:
            raise ValueError("corrected masks need --corrections-manifest (annotator, tool, what changed): provenance must be recorded")
        man = json.load(open(corrections_manifest))
        mask_dir_used = corrected_mask_dir
        for k in k_src:
            st = man["structures"][k]
            k_corr[k] = dict(annotator=man["annotator"], tool=man["tool"], protocol_version=man["protocol_version"],
                             date_utc=man["date_utc"], reviewed_unchanged=k in man.get("reviewed_unchanged", []), **st)
            if st["changed"]:
                k_src[k] = ("manually_corrected", f"{k_method} + manual correction in 3D Slicer")
    kidneys = {k: _load_mask(os.path.join(mask_dir_used, f"{k}.nii.gz"), ct_img)
               for k in ("kidney_right", "kidney_left")}

    # ---- Module 4 first: excreted contrast makes the HU stone threshold unreliable, so we must know about it
    sides_seg, urinary_report, lumen_mask = None, None, None
    if segment_urinary:
        excl = np.asanyarray(nib.load(bone_mask).dataobj) > 0 if bone_mask else None
        sides_seg, urinary_report, lumen_mask = urinary.segment_urinary(ct, kidneys, affine, exclude=excl)
    lumen_visible = bool(urinary_report and urinary_report["visibility"]["visible"])
    lumen_ref_hu, eff_threshold = None, hu_threshold
    if lumen_visible:
        lumen_ref_hu = float(np.median(ct[lumen_mask]))
        eff_threshold = max(hu_threshold, lumen_ref_hu + 150.0)     # only voxels clearly denser than the contrast
    contrast = stone_mod.assess_contrast(ct, kidneys)
    phase = meta.get("scan", {}).get("contrast_phase", "unknown")
    stones_skipped = contrast["likely_contrast"] and phase != "non_contrast"
    stone_corr = None
    if stones_skipped and not corrected_stones:
        labels, stones = np.zeros(ct.shape, dtype=np.uint16), []
    else:
        labels, stones = stone_mod.segment_stones(ct, kidneys, spacing, eff_threshold, min_stone_mm3)
        if corrected_stones:                       # expert label map replaces the threshold baseline
            cl_img = nib.load(corrected_stones)
            if cl_img.shape[:3] != ct_img.shape[:3] or not np.allclose(cl_img.affine, ct_img.affine, atol=1e-3):
                raise ValueError("corrected stone labels: geometry differs from the CT (export from Slicer with the CT as reference volume)")
            baseline = labels
            labels, stones = stone_mod.stones_from_labels(ct, np.asanyarray(cl_img.dataobj), kidneys, spacing)
            cmp_ = evaluate.stone_level_metrics(labels, baseline, spacing)     # expert map judged against the baseline
            stone_corr = dict(source=os.path.basename(corrected_stones), baseline="HU threshold",
                              baseline_stones=cmp_["n_reference"], expert_stones=cmp_["n_predicted"],
                              baseline_stones_kept=cmp_["detected"], baseline_stones_removed_by_expert=cmp_["n_reference"] - cmp_["detected"],
                              stones_added_by_expert=cmp_["false_positives"], mean_abs_volume_change_pct=cmp_["mean_abs_volume_error_pct"])

    # ---- meshes ---------------------------------------------------------------------------
    os.makedirs(out_dir, exist_ok=True)
    structures, meshes, fov_cut = [], {}, []

    def add(sid, stype, side, mask, provenance, seg, target_mm, sigma_mm, max_faces, extra_meas, validation):
        raw = meshing.mask_to_mesh(mask, affine, target_mm=target_mm, sigma_mm=sigma_mm)
        opt = meshing.optimise_mesh(raw, taubin_iters=10 if stype == "kidney" else 5, max_faces=max_faces)
        export.write_glb(opt, sid, stype, os.path.join(out_dir, f"{sid}.glb"))
        rep = meshing.mesh_report(opt)
        rep["inspection"] = meshing.mesh_inspection(opt)
        if with_collision:
            cm, cinfo = meshing.collision_mesh(opt, max_faces=300 if stype == "kidney" else 120)
            export.write_glb(cm, f"{sid}_collision", stype, os.path.join(out_dir, f"{sid}_collision.glb"))
            rep["collision"] = dict(file=f"{sid}_collision.glb", **cinfo)
        rep["smoothing"] = f"gaussian(sigma={sigma_mm}mm) + taubin"
        rep["decimation_ratio"] = round(len(opt.faces) / max(len(raw.faces), 1), 4)
        meas = export.measurements(opt, extra_meas)
        meas["mask_volume_mm3"] = round(float(mask.sum() * np.prod(spacing)), 3)
        edge = stone_mod.touches_volume_edge(mask)
        meas["truncated_by_fov"] = bool(edge)
        if edge:
            rep["capped_at_fov_axes"] = edge
            fov_cut.append(sid)
        structures.append(dict(
            id=sid, type=stype, side=side, file=f"{sid}.glb", provenance=provenance,
            patient_specific=not synthetic, validated=validation is not None, segmentation=seg,
            measurements=meas, mesh_stats=rep, validation=validation))
        meshes[sid] = opt

    for k in ("kidney_right", "kidney_left"):
        add(k, "kidney", k.split("_")[1], kidneys[k], k_src[k][0],
            {**dict(method=k_src[k][1], tool_version="n/a" if synthetic else "see run log"),
             **({"correction": k_corr[k]} if k in k_corr else {})},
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
        add(s["id"], "stone", side, labels == s["label"], "manually_corrected" if stone_corr else "threshold_derived",
            ({**dict(method="expert label map (3D Slicer), started from the HU-threshold baseline"), "correction": stone_corr}
             if stone_corr else
             dict(method="HU threshold + connected components",
                  parameters=dict(hu_threshold=round(eff_threshold, 1), min_volume_mm3=min_stone_mm3, connectivity=26))),
            0.4, 0.4, 3000,
            dict(mean_hu=round(s["mean_hu"], 1), max_hu=round(s["max_hu"], 1), parent_kidney=s["parent_kidney"],
                 n_voxels=s["n_voxels"], **({"location": s["location"]} if "location" in s else {}),
                 detection_confidence="low" if (s["n_voxels"] <= stone_mod.LOW_CONFIDENCE_VOXELS or lumen_visible) else "normal"),
            validation)

    # ---- collecting-system centerlines: segmented from contrast lumen if visible, else generic placeholder (if requested)
    if generic_centerlines is None:
        generic_centerlines = synthetic          # real data: only on explicit request
    centerlines_file, cl_warnings, cl_source = None, [], None
    sides = None
    if sides_seg:
        sides = sides_seg
        cl_source = "segmented"
        cl_warnings = list(urinary_report.get("warnings", []))
        cl_limits = ["Centerlines are THRESHOLD-DERIVED from contrast-filled lumen (classical baseline). Not validated on real "
                     "excretory CT: review in 3D Slicer before use.",
                     "Each ureter ends where visible contrast ends, not necessarily at the bladder.",
                     "Radii are maximum-inscribed-sphere estimates from the lumen mask. Kidney meshes are solid: the calyx lumen is not a cavity inside them."]
        cl_by = "surgitwin_recon.urinary (Member 2)"
    if sides is None or not sides:
        sides = None
        if generic_centerlines:
            stone_info = [dict(id=s["id"], parent_kidney=s["measurements"]["parent_kidney"],
                               centroid_mm=s["measurements"]["centroid_mm"],
                               volume_mm3=s["measurements"]["mask_volume_mm3"])
                          for s in structures if s["type"] == "stone"]
            sides, cl_warnings = generic_collecting_system.generate(kidneys, stone_info, affine, ct.shape)
            cl_source = "generic"
            cl_limits = ["ALL centerlines and radii are GENERIC PLACEHOLDERS (provenance generic_supplement), not derived "
                         "from the CT lumen. Radii are test values, not measurements.",
                         "The ureter stops at the CT field-of-view limit, not at the bladder.",
                         "Kidney meshes are solid: the calyx lumen is not a cavity inside them."]
            cl_by = "surgitwin_recon.generic_collecting_system (Member 2)"
    if sides:
        cl_doc = centerline.build_document(meta["patient_id"], meta["study_id"], sides, synthetic, cl_limits, cl_by)
        probs, _ = centerline.validate_document(cl_doc)
        if probs:
            raise ValueError("centerlines failed validation: " + "; ".join(probs))
        centerlines_file = "centerlines.json"
        with open(os.path.join(out_dir, centerlines_file), "w") as f:
            json.dump(cl_doc, f, indent=1)

    # ---- metadata.json ----------------------------------------------------------------------
    all_pts = np.vstack([m.vertices for m in meshes.values()])
    centre_mm = (all_pts.min(0) + all_pts.max(0)) / 2
    limitations = [
        "Kidney and stone meshes do not provide a continuous, navigable urinary lumen.",
        "Stone segmentation is a threshold baseline; contrast in the collecting system can be mislabelled as stone.",
        "Segmentation metrics are agreement with a reference annotation, not clinical accuracy.",
    ]
    low = [s["id"] for s in structures if s["type"] == "stone" and s["measurements"].get("detection_confidence") == "low"]
    if low:
        limitations.append(f"{len(low)} candidate stone(s) ({', '.join(low)}) have only {stone_mod.LOW_CONFIDENCE_VOXELS} voxels or fewer at "
                           f"{'x'.join(f'{z:g}' for z in spacing)} mm resolution: they may be noise, vessel calcification or partial volume. "
                           "Review in 3D Slicer before use.")
    if lumen_visible:
        limitations.append(f"Excreted contrast is present (lumen median {lumen_ref_hu:.0f} HU): stones were accepted only above "
                           f"{eff_threshold:.0f} HU, so stones less dense than that are invisible and every stone is marked low confidence.")
    if fov_cut:
        limitations.append(f"{', '.join(fov_cut)} touch the CT volume edge: the field of view cuts them off, the mesh is closed with a flat "
                           "artificial cap and its volume underestimates the true structure.")
    if stones_skipped:
        limitations.append(f"Stone detection was SKIPPED: kidney median HU {contrast['kidney_median_hu']} suggests contrast enhancement "
                           "and the HU-threshold baseline would label enhancing tissue as stone. Provide contrast_phase = non_contrast to override.")
    if kidney_mask_dir is not None and not synthetic:
        limitations.append("Kidney masks are AI output (TotalSegmentator) and have not been compared with a reference annotation.")
    if synthetic:
        limitations.insert(0, "SYNTHETIC TEST DATA. Kidney masks are the generator's ground truth, not an AI result.")
    if urinary_report is not None and not urinary_report["visibility"]["visible"]:
        uro_reason = ((urinary_report["visibility"]["reason"] or "not_visible_in_scan") +
                      (" A generic placeholder centerline is provided (centerlines.json, provenance generic_supplement)."
                       if cl_source == "generic" else ""))
    elif centerlines_file:
        uro_reason = ("No mesh: only centerlines exist (centerlines.json, provenance "
                      f"{'threshold_derived' if cl_source == 'segmented' else 'generic_supplement'}).")
    else:
        uro_reason = "Not generated: urinary-structure segmentation (Module 4) was not run for this package."
    not_available = [dict(type=n, reason=uro_reason) for n in ("ureter", "renal_pelvis", "calyx")]
    if stones_skipped:
        not_available.insert(0, dict(type="stone", reason="Stone detection skipped: kidney HU suggests contrast enhancement."))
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
        structures=structures, quality=dict(contrast_assessment=contrast, stone_detection_skipped=bool(stones_skipped),
                                              **({"urinary_assessment": {k: urinary_report[k] for k in ("method", "visibility", "sides") if k in urinary_report}}
                                                 if urinary_report is not None else {})),
        not_available=not_available,
        limitations=limitations)
    if centerlines_file:
        package["centerlines_file"] = centerlines_file
        package["centerline_warnings"] = cl_warnings
        package["centerlines_source"] = cl_source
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
    ap.add_argument("--corrected-stones", default=None, help="expert stone label map (NIfTI, CT grid) replacing the threshold baseline")
    ap.add_argument("--with-collision", action="store_true", help="also write <id>_collision.glb (low-poly physics proxy)")
    ap.add_argument("--corrected-masks", default=None, help="folder of kidney masks corrected in 3D Slicer (needs --corrections-manifest)")
    ap.add_argument("--corrections-manifest", default=None)
    ap.add_argument("--segment-urinary", action="store_true", help="Module 4: centerlines from contrast-filled lumen (excretory CT)")
    ap.add_argument("--bone-mask", default=None, help="NIfTI bone mask to exclude from the lumen threshold (e.g. TotalSegmentator bones)")
    ap.add_argument("--generic-centerlines", dest="generic_centerlines", action="store_true", default=None,
                    help="add generic PLACEHOLDER centerlines (default on for synthetic cases, off for real data)")
    a = ap.parse_args()
    pkg = run(a.case, a.out, a.kidney_masks, a.hu_threshold, generic_centerlines=a.generic_centerlines,
               segment_urinary=a.segment_urinary, bone_mask=a.bone_mask,
               corrected_mask_dir=a.corrected_masks, corrections_manifest=a.corrections_manifest,
               with_collision=a.with_collision, corrected_stones=a.corrected_stones)
    print(f"Wrote {len(pkg['structures'])} structures to {a.out}")
    for s in pkg["structures"]:
        m, st = s["measurements"], s["mesh_stats"]
        print(f"  {s['id']:13s} {s['side']:5s} vol={m['volume_mm3']:9.1f} mm3  faces={st['faces']:6d} "
              f"watertight={st['watertight']}  prov={s['provenance']}")


if __name__ == "__main__":
    main()
