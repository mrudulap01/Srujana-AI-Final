import json
import os
import subprocess
import sys

import jsonschema
import nibabel as nib
import numpy as np
import pytest
import trimesh

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
sys.path.insert(0, ROOT)

from surgitwin_recon import ct_validation, evaluate, export, meshing, pipeline  # noqa: E402
from surgitwin_recon.stones import segment_stones  # noqa: E402


@pytest.fixture(scope="session")
def case(tmp_path_factory):
    d = str(tmp_path_factory.mktemp("case") / "syn")
    subprocess.check_call([sys.executable, os.path.join(ROOT, "tools", "make_synthetic_case.py"), "--out", d],
                          stdout=subprocess.DEVNULL)
    return d


@pytest.fixture(scope="session")
def package(case, tmp_path_factory):
    out = str(tmp_path_factory.mktemp("pkg") / "patient_model_TEST")
    meta = pipeline.run(case, out)
    return out, meta


@pytest.fixture(scope="session")
def truth(case):
    return json.load(open(os.path.join(case, "gt", "ground_truth.json")))


def S(meta, sid):
    return next(s for s in meta["structures"] if s["id"] == sid)


# ---------------- input contract ----------------
def test_input_contract_passes(case):
    problems, _ = ct_validation.validate(case)
    assert problems == []


def test_input_contract_rejects_raw_pixels_and_wrong_orientation(case, tmp_path):
    import shutil
    d = str(tmp_path / "bad")
    shutil.copytree(case, d)
    img = nib.load(os.path.join(d, "ct_volume.nii.gz"))
    raw = (np.asanyarray(img.dataobj).astype(np.int32) + 1024).astype(np.int16)
    aff = img.affine.copy(); aff[0, 0] *= -1
    b = nib.Nifti1Image(raw, aff); b.set_qform(aff, code=1); b.set_sform(aff, code=1)
    nib.save(b, os.path.join(d, "ct_volume.nii.gz"))
    problems, _ = ct_validation.validate(d)
    assert any("orientation" in p for p in problems)
    assert any("HU" in p for p in problems)
    with pytest.raises(ValueError):
        pipeline.run(d, str(tmp_path / "o"))


def test_mask_geometry_mismatch_is_rejected(case, tmp_path):
    img = nib.load(os.path.join(case, "ct_volume.nii.gz"))
    with pytest.raises(ValueError):
        pipeline._load_mask(os.path.join(case, "gt", "kidney_left.nii.gz"),
                            nib.Nifti1Image(np.zeros((5, 5, 5)), np.eye(4)))
    assert img is not None


# ---------------- stone detection ----------------
def test_three_stones_found_with_correct_sides(package, truth):
    _, meta = package
    stones = [s for s in meta["structures"] if s["type"] == "stone"]
    assert len(stones) == 3
    found = sorted((s["side"], tuple(np.round(s["measurements"]["centroid_mm"], 0))) for s in stones)
    assert sum(s["side"] == "right" for s in stones) == 2
    assert sum(s["side"] == "left" for s in stones) == 1
    for t in truth["stones"]:
        d = [np.linalg.norm(np.array(s["measurements"]["centroid_mm"]) - np.array(t["centre_mm"])) for s in stones]
        assert min(d) < 1.0, f"stone {t['id']} not located within 1 mm"
        best = stones[int(np.argmin(d))]
        assert best["side"] == t["side"]


def test_stone_metrics_vs_synthetic_truth(package):
    _, meta = package
    for s in meta["structures"]:
        if s["type"] == "stone":
            v = s["validation"]
            assert v["dice"] > 0.8 and v["hausdorff_max_mm"] < 3.0


def test_metrics_functions():
    a = np.zeros((20, 20, 20), bool); a[5:15, 5:15, 5:15] = True
    assert evaluate.overlap_metrics(a, a)["dice"] == 1.0
    b = np.zeros_like(a); b[5:15, 5:15, 10:20] = True
    m = evaluate.overlap_metrics(a, b)
    assert 0.45 < m["dice"] < 0.55 and 0.3 < m["iou"] < 0.4
    sm = evaluate.surface_metrics(a, a, (1, 1, 1))
    assert sm["hausdorff_max_mm"] == 0.0


# ---------------- meshes ----------------
def test_meshes_watertight_and_volume_matches_mask(package):
    _, meta = package
    for s in meta["structures"]:
        assert s["mesh_stats"]["watertight"], s["id"]
        assert s["mesh_stats"]["mesh_volume_mm3"] > 0
        m = s["measurements"]
        assert abs(m["volume_mm3"] / m["mask_volume_mm3"] - 1) < 0.02, s["id"]


def test_physical_scale_preserved_anisotropic_spacing():
    mask = np.zeros((40, 40, 40), bool); mask[10:30, 12:28, 8:32] = True   # 20 x 16 x 24 voxels
    aff = np.diag([1.0, 1.0, 3.0, 1.0]); aff[:3, 3] = [-20, -20, 5]
    m = meshing.mask_to_mesh(mask, aff, target_mm=1.0, sigma_mm=0.5)
    ext = m.bounds[1] - m.bounds[0]
    assert np.allclose(ext, [20, 16, 72], atol=1.5)             # mm, z stretched by 3
    assert np.allclose(m.bounds[0], [-10 - 0.5, -8 - 0.5, 29 - 1.5], atol=1.5)  # position preserved


def test_kidney_sides_and_sizes(package, truth):
    _, meta = package
    r, l = S(meta, "kidney_right"), S(meta, "kidney_left")
    assert r["measurements"]["centroid_mm"][0] > 0 > l["measurements"]["centroid_mm"][0]   # RAS: right = +x
    assert r["measurements"]["volume_mm3"] > l["measurements"]["volume_mm3"]               # asymmetry check
    for s in (r, l):
        assert s["provenance"] == "synthetic_ground_truth" and s["patient_specific"] is False


def test_stones_inside_their_parent_kidney(package):
    out, meta = package
    for s in meta["structures"]:
        if s["type"] == "stone":
            kid = S(meta, s["measurements"]["parent_kidney"])
            c = np.array(s["measurements"]["centroid_mm"])
            lo, hi = np.array(kid["measurements"]["bbox_min_mm"]), np.array(kid["measurements"]["bbox_max_mm"])
            assert np.all(c > lo) and np.all(c < hi)


# ---------------- GLB export / coordinates ----------------
def _load_glb(path):
    sc = trimesh.load(path, file_type="glb", force="scene")
    return sc, sc.dump(concatenate=True)


def test_glb_files_exist_and_node_names_match_ids(package):
    out, meta = package
    for s in meta["structures"]:
        path = os.path.join(out, s["file"])
        assert os.path.isfile(path)
        sc, _ = _load_glb(path)
        assert s["id"] in list(sc.graph.nodes_geometry), f"node name for {s['id']}"
        assert s["id"] in sc.geometry


def test_glb_roundtrip_position_scale_and_unity_mapping(package):
    out, meta = package
    for s in meta["structures"]:
        _, g = _load_glb(os.path.join(out, s["file"]))
        # metres: kidney ~ 0.1 m, stones ~ millimetres
        ext = g.bounds[1] - g.bounds[0]
        assert ext.max() < 0.2 and ext.max() > 0.002
        # invert GLB mapping -> patient RAS mm must reproduce the stored centroid
        ras = export.glb_m_to_ras_mm(g.vertices)
        back = trimesh.Trimesh(ras, g.faces, process=False)
        assert np.allclose(back.center_mass, s["measurements"]["centroid_mm"], atol=0.05)
        # GLB mapping is a rotation: signed volume stays positive with the SAME winding
        assert g.volume > 0
        # Unity via glTFast >= 4.0: X axis inverted, winding flipped by the importer
        u = g.vertices * np.array([-1.0, 1.0, 1.0])
        flipped = trimesh.Trimesh(u, g.faces[:, ::-1], process=False)
        assert flipped.volume > 0
        assert np.allclose(flipped.center_mass, s["measurements"]["centroid_unity_m"], atol=1e-5)
        # independent of the helper functions: unity == (x_R, z_S, y_A) of the original patient coords
        c = np.array(s["measurements"]["centroid_mm"]) * 1e-3
        assert np.allclose(flipped.center_mass, [c[0], c[2], c[1]], atol=1e-5)


def test_unity_left_right_sign(package):
    _, meta = package
    r, l = S(meta, "kidney_right"), S(meta, "kidney_left")
    assert r["measurements"]["centroid_unity_m"][0] > 0 > l["measurements"]["centroid_unity_m"][0]


def test_glb_has_normals_and_material(package):
    out, meta = package
    _, g = _load_glb(os.path.join(out, "kidney_right.glb"))
    assert g.vertex_normals.shape == g.vertices.shape
    raw = open(os.path.join(out, "kidney_right.glb"), "rb").read()
    assert b"NORMAL" in raw and b"baseColorFactor" in raw


# ---------------- metadata ----------------
def test_metadata_validates_against_schema(package):
    out, meta = package
    schema = json.load(open(os.path.join(ROOT, "schemas", "model_package_metadata.schema.json")))
    jsonschema.validate(json.load(open(os.path.join(out, "metadata.json"))), schema)


def test_synthetic_flagged_and_limitations_present(package):
    out, meta = package
    assert meta["is_synthetic"] is True and "SYNTHETIC" in meta["data_warning"]
    assert any("SYNTHETIC" in x for x in meta["limitations"])
    assert {n["type"] for n in meta["not_available"]} >= {"ureter", "renal_pelvis"}
    ids = {s["id"] for s in meta["structures"]}
    assert not any(f.startswith("ureter") for f in os.listdir(out))   # absent, not faked
    assert ids == {f[:-4] for f in os.listdir(out) if f.endswith(".glb") and f != meta["combined_file"]}
    assert os.path.isfile(os.path.join(out, meta["combined_file"]))


def test_validated_flag_only_with_metrics(package):
    _, meta = package
    for s in meta["structures"]:
        assert s["validated"] == (s["validation"] is not None)
        if s["type"] == "kidney":
            assert s["validated"] is False


# ---- v1.1: kidney scaling + stone estimates -------------------------------------------------------------------
def test_stone_estimates_and_mass_arithmetic():
    from surgitwin_recon import stone_props as sp
    e = sp.estimate(100.0, 300.0, 400.0, "non_contrast")
    assert e["composition_estimate"] == "uric_acid_like" and e["estimated_mass_mg"] == round(100 * 1.6, 2)
    big = sp.estimate(500.0, 1900.0, 2600.0)
    assert big["composition_estimate"].startswith("dense_calcium") and big["estimate_confidence"] == "low"
    assert "small stone" in " ".join(sp.estimate(5.0, 900.0, 950.0)["estimate_caveats"])


def test_kidney_scale_keeps_stone_size_and_moves_it_with_kidney(tmp_path):
    import json
    from surgitwin_recon import pipeline
    case = os.path.join(os.path.dirname(__file__), "..", "test_data", "synthetic_case_001")
    a, b = tmp_path / "a", tmp_path / "b"
    pipeline.run(case, str(a))
    pipeline.run(case, str(b), kidney_scale=1.2)
    A = {s["id"]: s["measurements"] for s in json.load(open(a / "metadata.json"))["structures"]}
    B = json.load(open(b / "metadata.json"))
    assert B["modifications"]["kidney_scale"] == 1.2 and any("MODIFIED" in x for x in B["limitations"])
    M = {s["id"]: s["measurements"] for s in B["structures"]}
    assert abs(M["kidney_right"]["volume_mm3"] / A["kidney_right"]["volume_mm3"] - 1.2 ** 3) < 0.02
    assert abs(M["stone_001"]["volume_mm3"] - A["stone_001"]["volume_mm3"]) < 0.5      # stone size unchanged
    assert M["stone_001"]["centroid_mm"] != A["stone_001"]["centroid_mm"]              # but it moved
    with pytest.raises(ValueError):
        pipeline.run(case, str(tmp_path / "c"), kidney_scale=9.0)


def test_contrast_guard_skips_instead_of_inventing_stones(tmp_path):
    """Bright (contrast-like) kidneys + low threshold must NOT yield dozens of fake stones."""
    import json, shutil
    import nibabel as nib
    from surgitwin_recon import pipeline
    src = os.path.join(os.path.dirname(__file__), "..", "test_data", "synthetic_case_001")
    case = tmp_path / "case"; shutil.copytree(src, case)
    img = nib.load(case / "ct_volume.nii.gz"); ct = np.asanyarray(img.dataobj).astype(np.float32)
    k = (np.asanyarray(nib.load(case / "gt/kidney_right.nii.gz").dataobj) > 0) | (np.asanyarray(nib.load(case / "gt/kidney_left.nii.gz").dataobj) > 0)
    ct[k] = 170 + np.random.default_rng(0).normal(0, 12, k.sum())
    nib.save(nib.Nifti1Image(np.rint(ct).astype(np.int16), img.affine, img.header), case / "ct_volume.nii.gz")
    pipeline.run(str(case), str(tmp_path / "o"))
    m = json.load(open(tmp_path / "o" / "metadata.json"))
    assert m["stone_detection"]["status"] == "skipped_contrast_suspected" and m["stone_detection"]["suggested_stone_hu"] >= 350
    assert not [s for s in m["structures"] if s["type"] == "stone"] and any("STONE DETECTION SKIPPED" in x for x in m["limitations"])
    pipeline.run(str(case), str(tmp_path / "o2"), hu_threshold=500.0)          # explicit higher threshold is allowed
    assert json.load(open(tmp_path / "o2" / "metadata.json"))["stone_detection"]["status"] == "ran"
