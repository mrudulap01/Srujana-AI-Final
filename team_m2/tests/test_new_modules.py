import glob
import json
import os
import shutil
import subprocess
import sys
import zipfile

import nibabel as nib
import numpy as np
import pytest

from conftest import ROOT
from surgitwin_recon import (centerline as cl, centerline_eval, corrections, ct_validation, evaluate, kidney_ai, meshing,
                             nifti_import, pipeline, stones as stone_mod, urinary)
from surgitwin_recon.package import build_package

REAL = os.path.join(ROOT, "test_data", "real_sample")
HAVE_REAL = os.path.exists(os.path.join(REAL, "example_ct_sm.nii.gz"))
HAVE_TS_OUT = os.path.exists(os.path.join(REAL, "ts_out", "kidney_left.nii.gz"))
HAVE_TS = bool(glob.glob(os.path.expanduser("~/.totalsegmentator/nnunet/results/Dataset297*/*/fold_0/checkpoint_final.pth")))


def _save(arr, aff, path):
    im = nib.Nifti1Image(arr, aff); im.set_qform(aff, code=1); im.set_sform(aff, code=1); nib.save(im, path)


def _modify_case(case, dst, hu_edit=None, aff_edit=None, meta_edit=None):
    shutil.copytree(case, dst)
    img = nib.load(os.path.join(dst, "ct_volume.nii.gz"))
    arr, aff = np.asanyarray(img.dataobj).astype(np.int32), img.affine.copy()
    if hu_edit:
        arr = hu_edit(arr, dst)
    if aff_edit:
        aff = aff_edit(aff)
    _save(np.clip(arr, -1024, 3071).astype(np.int16), aff, os.path.join(dst, "ct_volume.nii.gz"))
    m = json.load(open(os.path.join(dst, "ct_metadata.json")))
    m["affine_ras"] = aff.tolist(); m["voxel_spacing_mm"] = [float(z) for z in nib.load(os.path.join(dst, "ct_volume.nii.gz")).header.get_zooms()[:3]]
    if meta_edit:
        meta_edit(m)
    json.dump(m, open(os.path.join(dst, "ct_metadata.json"), "w"))
    return dst


def _rot_x(deg):
    def f(a):
        th = np.deg2rad(deg)
        a[:3, :3] = np.array([[1, 0, 0], [0, np.cos(th), -np.sin(th)], [0, np.sin(th), np.cos(th)]]) @ a[:3, :3]
        return a
    return f


@pytest.fixture(scope="module")
def excretory(case, tmp_path_factory):
    out = str(tmp_path_factory.mktemp("exc") / "e")
    subprocess.check_call([sys.executable, os.path.join(ROOT, "tools", "make_excretory_case.py"), "--src", case, "--out", out],
                          stdout=subprocess.DEVNULL)
    return out


# ============================================================ validator v1.1 rules
@pytest.mark.parametrize("deg,ok", [(0.0, True), (0.4, True), (1.0, True), (1.5, False), (8.0, False)])
def test_validator_rotation_rule(case, tmp_path, deg, ok):
    d = _modify_case(case, str(tmp_path / "r"), aff_edit=_rot_x(deg))
    problems, warns = ct_validation.validate(d)
    assert (problems == []) == ok, problems
    if ok and deg > 0.05:
        assert any("rotation" in w for w in warns)
    if not ok:
        assert any("oblique" in p for p in problems)


def test_validator_rejects_shear(case, tmp_path):
    def shear(a):
        a[0, 1] += 0.05
        return a
    problems, _ = ct_validation.validate(_modify_case(case, str(tmp_path / "s"), aff_edit=shear))
    assert any("shear" in p for p in problems)


def test_validator_per_slice_intercept_and_cropped_ct_only_warns(case, tmp_path):
    def meta(m):
        m["hu_rescale"].update(slope="per_slice", intercept="per_slice")
    d = _modify_case(case, str(tmp_path / "c"), hu_edit=lambda a, _: np.clip(a, -300, None), meta_edit=meta)
    problems, warns = ct_validation.validate(d)
    assert problems == [] and any("no air-range" in w for w in warns)
    m = json.load(open(os.path.join(d, "ct_metadata.json"))); m["hu_rescale"]["intercept"] = "varies"
    json.dump(m, open(os.path.join(d, "ct_metadata.json"), "w"))
    assert any("intercept" in p for p in ct_validation.validate(d)[0])


# ============================================================ meshing: rotation and field-of-view edges
def test_mesh_position_exact_under_rotated_affine():
    shape = (120, 120, 100)
    for deg in (0.0, 1.0):
        A = np.eye(4); A[:3, :3] = _rot_x(deg)(np.diag([1.5, 1.5, 2.0, 1.0]))[:3, :3]; A[:3, 3] = [-90, -100, -100]
        ii, jj, kk = np.meshgrid(*[np.arange(n) for n in shape], indexing="ij")
        mask = ((ii - 90) ** 2 + (jj - 100) ** 2 + (kk - 80) ** 2) <= 64
        idx = np.argwhere(mask); truth = (A @ np.c_[idx, np.ones(len(idx))].T).T[:, :3].mean(0)
        m = meshing.mask_to_mesh(mask, A, target_mm=0.5, sigma_mm=0.4)
        assert np.linalg.norm(m.center_mass - truth) < 0.1 and m.volume > 0


def test_mask_touching_volume_edge_gives_closed_mesh():
    mask = np.zeros((40, 40, 40), bool); mask[10:30, 10:30, 0:15] = True            # touches z = 0
    m = meshing.optimise_mesh(meshing.mask_to_mesh(mask, np.diag([1.0, 1.0, 1.0, 1.0])))
    assert m.is_watertight and m.volume > 0
    assert abs(m.volume / mask.sum() - 1) < 0.03
    assert stone_mod.touches_volume_edge(mask) == [2]


def test_mesh_inspection_and_collision_proxy():
    mask = np.zeros((50, 50, 50), bool); ii, jj, kk = np.meshgrid(*[np.arange(50)] * 3, indexing="ij")
    mask = ((ii - 25) ** 2 + (jj - 25) ** 2 + (kk - 25) ** 2) <= 15 ** 2
    m = meshing.optimise_mesh(meshing.mask_to_mesh(mask, np.eye(4)), max_faces=3000)
    ins = meshing.mesh_inspection(m)
    assert ins["watertight"] and ins["positive_volume"] and ins["boundary_edges"] == 0 and ins["nonmanifold_edges"] == 0
    assert ins["euler_number"] == 2 and ins["connected_components"] == 1 and ins["triangle_quality"]["p5"] > 0.3 and ins["triangle_quality"]["min"] > 0
    c, info = meshing.collision_mesh(m, max_faces=200)
    assert info["faces"] <= 200 and info["watertight"] and 0.85 < info["volume_ratio_vs_mesh"] < 1.1


# ============================================================ stones: contrast guard, confidence
def test_enhanced_kidney_skips_stone_detection(case, tmp_path):
    def enhance(arr, d):
        for k in ("kidney_right", "kidney_left"):
            m = np.asanyarray(nib.load(os.path.join(d, "gt", f"{k}.nii.gz")).dataobj) > 0
            arr[m] = 160 + (arr[m] - 32)                    # nephrographic-like parenchyma ~160 HU
        return arr
    d = _modify_case(case, str(tmp_path / "enh"), hu_edit=enhance)
    meta = pipeline.run(d, str(tmp_path / "out"))
    assert meta["quality"]["stone_detection_skipped"] and not [s for s in meta["structures"] if s["type"] == "stone"]
    assert any(n["type"] == "stone" for n in meta["not_available"]) and any("SKIPPED" in l for l in meta["limitations"])


def test_low_confidence_flag_for_tiny_candidates(package):
    _, meta = package
    for s in meta["structures"]:
        if s["type"] == "stone":
            assert s["measurements"]["n_voxels"] >= 1 and s["measurements"]["detection_confidence"] in ("normal", "low")


def test_stone_level_metrics_known_cases():
    sp = (1.0, 1.0, 1.0)
    ref = np.zeros((40, 40, 40), np.uint16); pred = np.zeros_like(ref)
    ref[5:9, 5:9, 5:9] = 1                      # 4 mm stone, detected
    ref[20:32, 20:32, 20:32] = 2                # 12 mm stone, missed
    ref[5:7, 30:32, 30:32] = 3                  # tiny stone, detected
    pred[5:9, 5:9, 5:10] = 1; pred[5:7, 30:32, 30:32] = 2
    pred[35:38, 5:8, 5:8] = 3                   # false positive
    r = evaluate.stone_level_metrics(pred, ref, sp)
    assert (r["n_reference"], r["detected"], r["false_positives"]) == (3, 2, 1)
    assert r["sensitivity"] == pytest.approx(0.667, abs=1e-3)
    assert r["by_size_band"][">10"]["sensitivity"] == 0.0 and r["by_size_band"]["<3"]["sensitivity"] == 1.0
    assert r["mean_centroid_error_mm"] is not None


# ============================================================ NIfTI import
def test_nifti_import_preserves_physical_positions_from_lps(case, tmp_path):
    src = nib.load(os.path.join(case, "ct_volume.nii.gz"))
    ornt = nib.orientations.ornt_transform(nib.orientations.io_orientation(src.affine), nib.orientations.axcodes2ornt(("L", "P", "S")))
    arr = nib.orientations.apply_orientation(np.asanyarray(src.dataobj), ornt)
    aff = src.affine @ nib.orientations.inv_ornt_aff(ornt, src.shape)
    _save(arr, aff, str(tmp_path / "lps.nii.gz")); assert nib.aff2axcodes(aff) == ("L", "P", "S")
    meta, problems, _ = nifti_import.nifti_to_processed(str(tmp_path / "lps.nii.gz"), str(tmp_path / "p"), "ST-X", "S-X")
    new = nib.load(str(tmp_path / "p" / "ct_volume.nii.gz")); assert problems == [] and nib.aff2axcodes(new.affine) == ("R", "A", "S")
    a, b, rng = np.asanyarray(src.dataobj), np.asanyarray(new.dataobj), np.random.default_rng(0)
    for _ in range(100):
        i = tuple(int(rng.integers(0, s)) for s in a.shape); w = (src.affine @ np.append(i, 1))[:3]
        j = np.rint(np.linalg.inv(new.affine) @ np.append(w, 1))[:3].astype(int)
        assert a[i] == b[tuple(j)]


def test_nifti_import_rejects_raw_pixel_values(case, tmp_path):
    src = nib.load(os.path.join(case, "ct_volume.nii.gz"))
    _save((np.asanyarray(src.dataobj).astype(np.int32) + 1024).astype(np.int16), src.affine, str(tmp_path / "raw.nii.gz"))
    with pytest.raises(ValueError, match="Hounsfield"):
        nifti_import.nifti_to_processed(str(tmp_path / "raw.nii.gz"), str(tmp_path / "o"), "ST-X", "S-X")


# ============================================================ AI kidney wrapper checks (no model needed)
def _masks(case, tmp, swap=False, empty=None, shifted=False):
    d = tmp / "m"; d.mkdir(exist_ok=True)
    for k in ("kidney_right", "kidney_left"):
        src = "kidney_left" if swap and k == "kidney_right" else "kidney_right" if swap else k
        im = nib.load(os.path.join(case, "gt", f"{src}.nii.gz")); a = np.asanyarray(im.dataobj).copy()
        if empty == k:
            a[:] = 0
        aff = im.affine.copy()
        if shifted and k == "kidney_left":
            aff[0, 3] += 5
        _save(a, aff, str(d / f"{k}.nii.gz"))
    return str(d)


def test_kidney_checks_pass_swap_empty_and_geometry(case, tmp_path):
    ct = os.path.join(case, "ct_volume.nii.gz")
    ok = kidney_ai.check_masks(ct, _masks(case, tmp_path))
    assert ok["ok"] and not ok["warnings"]
    (tmp_path / "m").rename(tmp_path / "m_ok")
    sw = kidney_ai.check_masks(ct, _masks(case, tmp_path, swap=True))
    assert not sw["ok"] and any("SWAPPED" in p for p in sw["problems"])
    shutil.rmtree(tmp_path / "m")
    em = kidney_ai.check_masks(ct, _masks(case, tmp_path, empty="kidney_left"))
    assert not em["ok"] and any("empty" in p for p in em["problems"])
    shutil.rmtree(tmp_path / "m")
    gm = kidney_ai.check_masks(ct, _masks(case, tmp_path, shifted=True))
    assert not gm["ok"] and any("geometry" in p for p in gm["problems"])


@pytest.mark.skipif(not (HAVE_REAL and HAVE_TS and os.environ.get("RUN_TOTALSEG_TEST") == "1"),
                    reason="opt-in (needs ~1.5 GB free RAM): RUN_TOTALSEG_TEST=1 pytest tests/test_new_modules.py -k totalsegmentator; "
                           "needs the real sample (tools/fetch_real_sample.py) and TotalSegmentator weights")
def test_totalsegmentator_on_real_ct_end_to_end(tmp_path):
    out = str(tmp_path / "ts")
    subprocess.check_call([sys.executable, os.path.join(ROOT, "tools", "segment_kidneys.py"), "--ct", os.path.join(REAL, "example_ct_sm.nii.gz"),
                           "--out", out, "--fast"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=250)
    rep = json.load(open(os.path.join(out, "ai_kidney_report.json")))
    assert rep["ok"]
    for k in ("kidney_left", "kidney_right"):
        assert 60 < rep["structures"][k]["volume_ml"] < 200
    assert rep["structures"]["kidney_right"]["centroid_mm"][0] > rep["structures"]["kidney_left"]["centroid_mm"][0]


@pytest.mark.skipif(not (HAVE_REAL and HAVE_TS_OUT), reason="needs the real sample and its TotalSegmentator output")
def test_real_ct_package_is_closed_flagged_and_honest(tmp_path):
    meta = pipeline.run(os.path.join(REAL, "processed"), str(tmp_path / "p"), os.path.join(REAL, "ts_out"), segment_urinary=True)
    assert not meta["is_synthetic"] and meta["quality"]["contrast_assessment"]["likely_contrast"] is False
    for s in meta["structures"]:
        assert s["mesh_stats"]["watertight"]
        if s["type"] == "kidney":
            assert s["provenance"] == "ai_generated" and s["measurements"]["truncated_by_fov"] and s["patient_specific"]
    assert any("cut off" in l or "touch the CT volume edge" in l for l in meta["limitations"])
    assert any("AI output" in l for l in meta["limitations"])
    assert not os.path.exists(tmp_path / "p" / "centerlines.json")                # non-contrast: nothing invented
    assert all("not_visible_in_scan" in n["reason"] for n in meta["not_available"] if n["type"] in ("ureter", "calyx"))


@pytest.mark.skipif(not (HAVE_REAL and HAVE_TS_OUT), reason="needs the real sample and its TotalSegmentator output")
def test_real_ct_regression_against_upstream_reference():
    ref = os.path.join(REAL, "example_seg_fast_UPSTREAM.nii.gz")
    if not os.path.exists(ref):
        pytest.skip("upstream reference not downloaded")
    out = subprocess.check_output([sys.executable, os.path.join(ROOT, "tools", "evaluate_segmentation.py"), "--pred", os.path.join(REAL, "ts_out"),
                                   "--ref-multilabel", ref, "--task", "total", "--reference-kind", "model_output", "--ct",
                                   os.path.join(REAL, "example_ct_sm.nii.gz"), "--out", "/tmp/_reg"], stderr=subprocess.DEVNULL).decode()
    rep = json.load(open("/tmp/_reg.json"))
    assert rep["reference_kind"] == "model_output" and "NOT" in rep["caveat"].upper() or "not" in rep["caveat"]
    assert all(v["dice"] > 0.9 for v in rep["structures"].values())


# ============================================================ Module 4: urinary collecting system
def _load_exc(d):
    img = nib.load(os.path.join(d, "ct_volume.nii.gz"))
    g = lambda n: np.asanyarray(nib.load(os.path.join(d, "gt", f"{n}.nii.gz")).dataobj) > 0
    return img, np.asanyarray(img.dataobj).astype(np.float32), {k: g(k) for k in ("kidney_right", "kidney_left")}, g("bone"), g("lumen")


def test_urinary_recovers_known_centerlines(excretory):
    img, ct, kid, bone, lumen_gt = _load_exc(excretory)
    sides, rep, lumen = urinary.segment_urinary(ct, kid, img.affine, exclude=bone)
    assert rep["visibility"]["visible"] and set(sides) == {"right", "left"}
    assert evaluate.full_metrics(lumen, lumen_gt, img.header.get_zooms())["dice"] > 0.97
    doc = cl.build_document("P", "S", sides, True, ["x"], "t"); assert cl.validate_document(doc)[0] == []
    res = centerline_eval.compare(doc, json.load(open(os.path.join(excretory, "gt", "centerlines_gt.json"))))
    r, l = res["right"], res["left"]
    assert r["hub_error_mm"] < 2.0 and r["ureter_mean_dist_mm"] < 1.0 and r["n_calyces_rec"] == 3 and not r["unmatched_reference_calyces"]
    assert all(c["tip_error_mm"] < 2.0 for c in r["calyces"])
    assert l["hub_error_mm"] < 2.0 and l["ureter_mean_dist_mm"] < 1.0 and all(c["tip_error_mm"] < 2.0 for c in l["calyces"])
    # DOCUMENTED LIMIT: the left middle calyx holds a stone only ~6.6 mm from the hub; it merges into the pelvis and is lost
    assert l["n_calyces_rec"] == 2 and l["unmatched_reference_calyces"] == ["calyx_middle_left"]
    for s in sides.values():
        assert s["ureter"]["patient_specific"] is True and s["ureter"]["radius_source"] == "lumen_mask_edt"
        assert s["ureter"]["provenance_segments"][0]["provenance"] == "threshold_derived"


def test_urinary_says_not_visible_on_noncontrast_and_does_not_invent(case):
    img = nib.load(os.path.join(case, "ct_volume.nii.gz")); ct = np.asanyarray(img.dataobj).astype(np.float32)
    kid = {k: np.asanyarray(nib.load(os.path.join(case, "gt", f"{k}.nii.gz")).dataobj) > 0 for k in ("kidney_right", "kidney_left")}
    sides, rep, _ = urinary.segment_urinary(ct, kid, img.affine)
    assert sides == {} and rep["visibility"]["visible"] is False and "not_visible_in_scan" in rep["visibility"]["reason"]


def test_stones_alone_are_not_a_tube():
    shape = (60, 60, 60); ct = np.full(shape, 30, np.float32); kid = {"kidney_right": np.zeros(shape, bool), "kidney_left": np.zeros(shape, bool)}
    kid["kidney_right"][10:50, 10:50, 10:50] = True
    ii, jj, kk = np.meshgrid(*[np.arange(60)] * 3, indexing="ij")
    for c in ((20, 20, 20), (40, 40, 40)):                                          # two big separate stones, 2 x ~1100 mm3
        ct[((ii - c[0]) ** 2 + (jj - c[1]) ** 2 + (kk - c[2]) ** 2) <= 40] = 900
    vis = urinary.assess_visibility(urinary.candidate_lumen(ct, kid, (1, 1, 1))[0], kid, (1, 1, 1))
    assert vis["lumen_volume_near_kidneys_mm3"] > 800 and vis["visible"] is False   # volume alone would have fooled it


def test_pipeline_excretory_package_stones_not_contaminated_by_contrast(excretory, tmp_path):
    truth = json.load(open(os.path.join(excretory, "gt", "ground_truth.json")))
    meta = pipeline.run(excretory, str(tmp_path / "x"), segment_urinary=True, bone_mask=os.path.join(excretory, "gt", "bone.nii.gz"))
    stones = sorted([s for s in meta["structures"] if s["type"] == "stone"], key=lambda s: -s["measurements"]["volume_mm3"])
    assert len(stones) == 3
    for s, t in zip(stones, sorted(truth["stones"], key=lambda t: -t["analytic_volume_mm3"])):
        assert abs(s["measurements"]["volume_mm3"] / t["analytic_volume_mm3"] - 1) < 0.25, "contrast leaked into the stone mask"
        assert s["measurements"]["detection_confidence"] == "low"
        assert s["segmentation"]["parameters"]["hu_threshold"] > 450
    assert meta["centerlines_source"] == "segmented" and any("Excreted contrast" in l for l in meta["limitations"])
    c = json.load(open(tmp_path / "x" / "centerlines.json")); assert c["sides"]["right"]["ureter"]["patient_specific"] is True
    jsonschema_ok = __import__("jsonschema").validate(c, json.load(open(os.path.join(ROOT, "schemas", "centerlines.schema.json"))))
    assert jsonschema_ok is None


def test_strict_zip_never_references_missing_centerlines(excretory, tmp_path):
    out = str(tmp_path / "z.zip")
    meta = build_package(excretory, out, segment_urinary=True, bone_mask=os.path.join(excretory, "gt", "bone.nii.gz"))
    assert "centerlines_file" not in meta and "centerlines.json" not in zipfile.ZipFile(out).namelist()


# ============================================================ Module 5: corrections
def test_corrections_provenance_only_for_changed_structures(case, tmp_path):
    ct = os.path.join(case, "ct_volume.nii.gz"); ai = str(tmp_path / "ai"); co = str(tmp_path / "co")
    os.makedirs(ai); os.makedirs(co)
    for k in ("kidney_right", "kidney_left"):
        im = nib.load(os.path.join(case, "gt", f"{k}.nii.gz")); a = np.asanyarray(im.dataobj) > 0
        _save(a.astype(np.uint8), im.affine, os.path.join(ai, f"{k}.nii.gz"))
        c = a.copy()
        if k == "kidney_left":
            idx = np.argwhere(a)[:50]; c[tuple(idx.T)] = False                       # expert removes 50 voxels
        _save(c.astype(np.uint8), im.affine, os.path.join(co, f"{k}.nii.gz"))
    st = corrections.compare(ct, ai, co, ["kidney_left", "kidney_right"])
    assert st["kidney_left"]["changed"] and st["kidney_left"]["voxels_removed"] == 50 and st["kidney_left"]["provenance"] == "manually_corrected"
    assert not st["kidney_right"]["changed"] and st["kidney_right"]["provenance"] == "ai_generated"
    man = str(tmp_path / "m.json"); corrections.write_manifest(man, st, "TEST ANNOTATOR", reviewed_unchanged=["kidney_right"])
    meta = pipeline.run(case, str(tmp_path / "pk"), ai, corrected_mask_dir=co, corrections_manifest=man, force_synthetic=True, gt_dir=os.path.join(case, "gt"))
    kid = {s["id"]: s for s in meta["structures"] if s["type"] == "kidney"}
    assert kid["kidney_left"]["provenance"] == "manually_corrected" and kid["kidney_left"]["segmentation"]["correction"]["voxels_removed"] == 50
    assert kid["kidney_right"]["provenance"] == "ai_generated" and kid["kidney_right"]["segmentation"]["correction"]["reviewed_unchanged"]
    with pytest.raises(ValueError, match="manifest"):
        pipeline.run(case, str(tmp_path / "pk2"), ai, corrected_mask_dir=co, force_synthetic=True, gt_dir=os.path.join(case, "gt"))


def test_corrections_reject_wrong_geometry(case, tmp_path):
    ai = tmp_path / "ai"; co = tmp_path / "co"; ai.mkdir(); co.mkdir()
    im = nib.load(os.path.join(case, "gt", "kidney_left.nii.gz")); a = np.asanyarray(im.dataobj)
    _save(a, im.affine, str(ai / "kidney_left.nii.gz"))
    _save(a[::2], im.affine, str(co / "kidney_left.nii.gz"))                         # exported on a different grid
    with pytest.raises(ValueError, match="geometry"):
        corrections.compare(os.path.join(case, "ct_volume.nii.gz"), str(ai), str(co), ["kidney_left"])


def test_expert_stone_map_replaces_threshold_and_handles_extrarenal_stones(case, tmp_path):
    img = nib.load(os.path.join(case, "ct_volume.nii.gz")); lab = np.asanyarray(nib.load(os.path.join(case, "gt", "stones_labels.nii.gz")).dataobj).copy()
    lab[lab == 2] = 0                                                               # expert deletes the tiny stone
    ii, jj, kk = np.meshgrid(*[np.arange(n) for n in lab.shape], indexing="ij"); lab[((ii - 95) ** 2 + (jj - 60) ** 2 + (kk - 30) ** 2) <= 9] = 9
    p = str(tmp_path / "expert.nii.gz"); _save(lab.astype(np.uint16), img.affine, p)
    meta = pipeline.run(case, str(tmp_path / "o"), corrected_stones=p)
    st = [s for s in meta["structures"] if s["type"] == "stone"]
    assert len(st) == 3 and all(s["provenance"] == "manually_corrected" for s in st)
    assert sorted(s["measurements"]["location"] for s in st) == ["extrarenal", "intrarenal", "intrarenal"]
    c = st[0]["segmentation"]["correction"]
    assert (c["baseline_stones"], c["baseline_stones_kept"], c["baseline_stones_removed_by_expert"], c["stones_added_by_expert"]) == (3, 2, 1, 1)
    with pytest.raises(ValueError, match="geometry"):
        bad = str(tmp_path / "bad.nii.gz"); _save(lab[::2].astype(np.uint16), img.affine, bad)
        pipeline.run(case, str(tmp_path / "o2"), corrected_stones=bad)


# ============================================================ package extras
def test_collision_files_are_added_only_on_request(case, tmp_path):
    a = str(tmp_path / "a.zip"); b = str(tmp_path / "b.zip")
    build_package(case, a); meta = build_package(case, b, with_collision=True)
    na, nb = zipfile.ZipFile(a).namelist(), zipfile.ZipFile(b).namelist()
    assert not any("collision" in n for n in na) and sorted(n for n in nb if "collision" in n) == \
        sorted(s["mesh_stats"]["collision"]["file"] for s in meta["structures"])
    assert all("/" not in n for n in nb)


# ============================================================ MONAI / PyTorch stack
def test_monai_pytorch_training_smoke():
    torch = pytest.importorskip("torch"); pytest.importorskip("monai")
    out = subprocess.check_output([sys.executable, os.path.join(ROOT, "tools", "train_stone_monai.py"), "--mode", "synthetic", "--steps", "60",
                                   "--out", "/tmp/_monai_smoke"], stderr=subprocess.DEVNULL, timeout=250).decode()
    r = json.load(open("/tmp/_monai_smoke.json"))
    assert r["loss_last10"] < r["loss_first10"] and r["val_dice_after"] > r["val_dice_before"] + 0.3
    assert "TOY" in r["warning"]
