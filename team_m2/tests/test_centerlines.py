import copy
import json
import os

import jsonschema
import nibabel as nib
import numpy as np
import pytest
from scipy import ndimage

from conftest import ROOT
from surgitwin_recon import centerline as cl
from surgitwin_recon import export, generic_collecting_system, slicer_import


@pytest.fixture(scope="module")
def doc(package):
    out, _ = package
    return json.load(open(os.path.join(out, "centerlines.json")))


@pytest.fixture(scope="module")
def geo(case):
    img = nib.load(os.path.join(case, "ct_volume.nii.gz"))
    masks = {k: np.asanyarray(nib.load(os.path.join(case, "gt", f"{k}.nii.gz")).dataobj) > 0
             for k in ("kidney_right", "kidney_left")}
    return dict(img=img, inv=np.linalg.inv(img.affine), masks=masks, shape=img.shape)


def inside(geo, kidney, ras_pt):
    i = np.rint((geo["inv"] @ np.append(ras_pt, 1.0))[:3]).astype(int)
    if np.any(i < 0) or np.any(i >= np.array(geo["shape"])):
        return False
    return bool(geo["masks"][kidney][tuple(i)])


def paths(doc):
    for s in doc["sides"].values():
        yield s["ureter"], s
        for c in s["calyces"]:
            yield c, s


# ---------------- file, schema, frame ----------------
def test_centerlines_file_validates(package, doc):
    out, meta = package
    schema = json.load(open(os.path.join(ROOT, "schemas", "centerlines.schema.json")))
    jsonschema.validate(doc, schema)
    problems, _ = cl.validate_document(doc)
    assert problems == []
    assert meta["centerlines_file"] == "centerlines.json"


def test_units_and_frame_are_glb_metres(doc, geo):
    assert doc["coordinate_system"]["frame"] == "glb_m" and doc["coordinate_system"]["units"] == "metres"
    assert doc["coordinate_system"]["unity_from_glb"] == [-1, 1, 1]
    lo = (geo["img"].affine @ np.array([0, 0, 0, 1.0]))[:3]
    hi = (geo["img"].affine @ np.array([*[s - 1 for s in geo["shape"]], 1.0]))[:3]
    for p, _ in paths(doc):
        ras = export.glb_m_to_ras_mm(np.array(p["points_m"]))
        assert np.all(ras >= lo - 1e-6) and np.all(ras <= hi + 1e-6), f"{p['id']} outside the CT field of view"
        assert 0.005 < p["length_m"] < 0.3


# ---------------- anatomy-level checks ----------------
def test_ureter_order_and_connection(doc, geo):
    for side, s in doc["sides"].items():
        u = s["ureter"]
        ras = export.glb_m_to_ras_mm(np.array(u["points_m"]))
        assert ras[-1][2] > ras[0][2]                              # distal (inferior) -> proximal (superior)
        assert inside(geo, s["kidney_id"], ras[-1])                # hub inside the kidney
        assert not inside(geo, s["kidney_id"], ras[0])             # distal end outside the kidney
        assert u["ends"]["distal"]["reaches_bladder"] is False     # synthetic FOV never reaches the bladder
        assert s["landmarks"][-1]["name"] == "pelvis_hub" and s["landmarks"][-1]["index"] == len(ras) - 1
        upj = next(l for l in s["landmarks"] if l["name"] == "ureteropelvic_junction")
        assert 0 < upj["index"] < len(ras) - 1
        r = np.array(u["radii_m"])
        assert r[-1] > r[upj["index"]] and r.min() == pytest.approx(r[upj["index"]], abs=3e-4)  # pelvis wide, UPJ narrow


def test_calyces_inside_kidney_and_start_at_hub(doc, geo):
    for side, s in doc["sides"].items():
        hub = np.array(s["ureter"]["points_m"][-1])
        assert len(s["calyces"]) >= 3
        for c in s["calyces"]:
            ras = export.glb_m_to_ras_mm(np.array(c["points_m"]))
            assert all(inside(geo, s["kidney_id"], p) for p in ras), c["id"]
            assert np.linalg.norm(np.array(c["points_m"][0]) - hub) < 1e-6
            assert c["parent"] == {"path": s["ureter"]["id"], "index": len(s["ureter"]["points_m"]) - 1}
            assert c["direction"] == "pelvis_to_tip"


def test_stones_are_attached_to_calyx_tips(doc, package):
    _, meta = package
    stones = {x["id"]: x for x in meta["structures"] if x["type"] == "stone"}
    seen = []
    for c, s in paths(doc):
        if c["type"] != "calyx" or not c["target_stone"]:
            continue
        st = stones[c["target_stone"]]
        tip = export.glb_m_to_ras_mm(np.array(c["points_m"][-1:]))[0]
        assert np.linalg.norm(tip - np.array(st["measurements"]["centroid_mm"])) < 0.5
        assert st["side"] == c["side"]
        req = (3 * st["measurements"]["mask_volume_mm3"] / (4 * np.pi)) ** (1 / 3) * 1e-3
        assert c["radii_m"][-1] >= req                              # lumen can hold the stone
        seen.append(c["target_stone"])
    assert sorted(seen) == sorted(stones)                          # every stone attached exactly once
    assert len([x for x in seen if stones[x]["side"] == "right"]) == 2


def test_everything_marked_generic_for_synthetic(doc):
    assert doc["is_synthetic"] and "SYNTHETIC" in doc["data_warning"]
    assert any("PLACEHOLDER" in x for x in doc["limitations"])
    for p, _ in paths(doc):
        assert p["patient_specific"] is False
        assert p["radius_source"] == "placeholder_not_measured"
        assert [sg["provenance"] for sg in p["provenance_segments"]] == ["generic_supplement"]


def test_left_right_and_unity_mapping(doc, package):
    _, meta = package
    kid = {k["id"]: k for k in meta["structures"] if k["type"] == "kidney"}
    for side, s in doc["sides"].items():
        hub_glb = np.array(s["ureter"]["points_m"][-1])
        hub_unity = hub_glb * np.array(doc["coordinate_system"]["unity_from_glb"])
        k = kid[s["kidney_id"]]["measurements"]
        lo = np.array(k["bbox_min_mm"]); hi = np.array(k["bbox_max_mm"])
        u_lo = export.ras_mm_to_unity_m(np.array([lo, hi])).min(axis=0)
        u_hi = export.ras_mm_to_unity_m(np.array([lo, hi])).max(axis=0)
        assert np.all(hub_unity > u_lo) and np.all(hub_unity < u_hi)   # hub inside the kidney in UNITY coords
        assert (hub_unity[0] > 0) == (side == "right")                 # Unity +X = patient right
        assert (hub_glb[0] > 0) == (side == "left")                    # GLB +X = patient left


# ---------------- resampling and validation ----------------
def test_resample_endpoints_spacing_and_straight_line():
    ctrl = [[0, 0, 0], [10, 0, 0]]
    p = cl.resample_polyline(ctrl, 1.0)
    assert np.allclose(p[0], ctrl[0]) and np.allclose(p[-1], ctrl[1]) and len(p) == 11
    curve = cl.resample_polyline([[0, 0, 0], [10, 5, 0], [20, 0, 5], [30, 8, 8]], 1.0)
    steps = np.linalg.norm(np.diff(curve, axis=0), axis=1)
    assert steps.max() - steps.min() < 0.2
    assert np.allclose(curve[-1], [30, 8, 8])
    with pytest.raises(ValueError):
        cl.resample_polyline([[1, 1, 1], [1, 1, 1]])


def test_validate_catches_problems(doc):
    d = copy.deepcopy(doc)
    d["sides"]["right"]["ureter"]["radii_m"] = d["sides"]["right"]["ureter"]["radii_m"][:-1]
    assert any("lengths differ" in p for p in cl.validate_document(d)[0])

    d = copy.deepcopy(doc)                                    # millimetres by mistake
    d["sides"]["left"]["calyces"][0]["points_m"] = [[v * 1000 for v in q] for q in d["sides"]["left"]["calyces"][0]["points_m"]]
    assert any("wrong units" in p for p in cl.validate_document(d)[0])

    d = copy.deepcopy(doc)                                    # calyx detached from hub
    d["sides"]["right"]["calyces"][0]["points_m"][0][0] += 0.01
    assert any("parent index" in p for p in cl.validate_document(d)[0])

    d = copy.deepcopy(doc)                                    # provenance gap
    d["sides"]["right"]["ureter"]["provenance_segments"][0]["to_index"] -= 3
    assert any("contiguously" in p for p in cl.validate_document(d)[0])

    d = copy.deepcopy(doc)                                    # lying about patient-specificity
    d["sides"]["right"]["ureter"]["patient_specific"] = True
    assert any("patient_specific" in p for p in cl.validate_document(d)[0])


# ---------------- generic generator on other kidneys ----------------
def _ellipsoid(shape, spacing, centre, radii):
    ii, jj, kk = np.meshgrid(*[np.arange(n) for n in shape], indexing="ij")
    w = np.stack([ii * spacing[0], jj * spacing[1], kk * spacing[2]]).astype(float)
    d = (w - np.array(centre)[:, None, None, None]) / np.array(radii)[:, None, None, None]
    return (d ** 2).sum(axis=0) <= 1


def test_generic_generator_robust_to_other_kidneys_and_many_stones():
    shape, sp = (90, 90, 110), (2.0, 2.0, 2.0)
    aff = np.diag([*sp, 1.0]); aff[:3, 3] = [-90, -90, -110]
    kr = _ellipsoid(shape, sp, (155, 70, 160), (14, 18, 38))      # right kidney at +x
    kl = _ellipsoid(shape, sp, (25, 70, 150), (14, 16, 33))
    stones = [dict(id=f"stone_{i:03d}", parent_kidney="kidney_right",
                   centroid_mm=list((aff @ np.append(np.array(c) , 1))[:3] if False else
                                    np.array(c) + aff[:3, 3]), volume_mm3=60.0 - 5 * i)
              for i, c in enumerate([(158, 72, 175), (150, 66, 150), (160, 75, 140), (152, 68, 165)], start=1)]
    sides, warnings = generic_collecting_system.generate({"kidney_right": kr, "kidney_left": kl}, stones, aff, shape)
    assert len(sides["right"]["calyces"]) == 4                     # 3 template + 1 extra for the 4th stone
    assert len(sides["left"]["calyces"]) == 3
    assert sorted(c["target_stone"] for c in sides["right"]["calyces"] if c["target_stone"]) == sorted(s["id"] for s in stones)
    d = cl.build_document("P", "S", sides, True, ["x"], "test")
    assert cl.validate_document(d)[0] == []


# ---------------- Slicer import ----------------
def _write_curve(path, ras_pts, cs="LPS"):
    pts = np.asarray(ras_pts, float) * (np.array([-1, -1, 1]) if cs == "LPS" else 1)
    json.dump({"markups": [{"type": "Curve", "coordinateSystem": cs, "coordinateUnits": "mm",
                            "controlPoints": [{"id": str(i), "position": list(p)} for i, p in enumerate(pts)]}]},
              open(path, "w"))


def test_slicer_curve_lps_and_ras_agree(tmp_path):
    ras = [[10, 20, 30], [12, 22, 40], [15, 25, 55]]
    _write_curve(tmp_path / "a.json", ras, "LPS")
    _write_curve(tmp_path / "b.json", ras, "RAS")
    assert np.allclose(slicer_import.read_slicer_curve(tmp_path / "a.json"), ras)
    assert np.allclose(slicer_import.read_slicer_curve(tmp_path / "b.json"), ras)
    json.dump({"markups": [{"type": "Curve", "coordinateSystem": "XYZ", "controlPoints": [{"position": [0, 0, 0]}] * 2}]},
              open(tmp_path / "c.json", "w"))
    with pytest.raises(ValueError):
        slicer_import.read_slicer_curve(tmp_path / "c.json")


def test_export_to_slicer_and_reimport_roundtrip(doc, tmp_path):
    spec = dict(patient_id=doc["patient_id"], study_id=doc["study_id"], is_synthetic=True, paths=[])
    for side, s in doc["sides"].items():
        for p in [s["ureter"]] + s["calyces"]:
            ras = export.glb_m_to_ras_mm(np.array(p["points_m"]))
            fn = f"{p['id']}.mrk.json"
            slicer_import.write_slicer_curve(ras, str(tmp_path / fn), name=p["id"])
            spec["paths"].append(dict(id=p["id"], type=p["type"], side=side, curve=fn, default_radius_mm=2.0,
                                      provenance="manually_corrected",
                                      **({"parent": s["ureter"]["id"]} if p["type"] == "calyx" else {})))
    new, warns = slicer_import.assemble(spec, base_dir=str(tmp_path))
    assert any("placeholder radius" in w for w in warns)
    for side, s in doc["sides"].items():
        for old, nw in zip([s["ureter"]] + s["calyces"], [new["sides"][side]["ureter"]] + new["sides"][side]["calyces"]):
            a = np.array(old["points_m"]); b = np.array(nw["points_m"])
            # distance from every original point to the re-imported curve
            dmin = np.array([np.linalg.norm(b - q, axis=1).min() for q in a])
            assert dmin.max() < 1.5e-3, f"{old['id']}: re-imported curve deviates {dmin.max()*1e3:.2f} mm"
            assert nw["radius_source"] == "default_placeholder"
            assert nw["patient_specific"] is True               # manually_corrected = patient-specific
    assert cl.validate_document(new)[0] == []


def test_assemble_generic_ranges_mark_not_visible_part(tmp_path):
    _write_curve(tmp_path / "u.json", [[0, 0, 0], [0, 0, 40], [0, 0, 80]])
    spec = dict(patient_id="P", study_id="S", paths=[dict(
        id="ureter_right", type="ureter", side="right", curve="u.json", provenance="manually_corrected",
        generic_ranges_mm=[[0, 30]], default_radius_mm=2.0)])
    d, _ = slicer_import.assemble(spec, base_dir=str(tmp_path))
    u = d["sides"]["right"]["ureter"]
    assert [sg["provenance"] for sg in u["provenance_segments"]] == ["generic_supplement", "manually_corrected"]
    assert u["patient_specific"] is False                          # any generic part => not fully patient-specific


def test_assemble_rejects_detached_calyx(tmp_path):
    _write_curve(tmp_path / "u.json", [[0, 0, 0], [0, 0, 40]])
    _write_curve(tmp_path / "c.json", [[10, 10, 60], [10, 10, 80]])      # starts far from the hub
    spec = dict(patient_id="P", study_id="S", paths=[
        dict(id="ureter_right", type="ureter", side="right", curve="u.json"),
        dict(id="calyx_a", type="calyx", side="right", curve="c.json", parent="ureter_right")])
    with pytest.raises(ValueError, match="parent"):
        slicer_import.assemble(spec, base_dir=str(tmp_path))


def test_radii_from_lumen_mask_matches_tube_radius(tmp_path):
    shape, sp, r_mm = (60, 60, 80), (0.5, 0.5, 0.5), 3.0
    aff = np.diag([*sp, 1.0])
    ii, jj, kk = np.meshgrid(*[np.arange(n) for n in shape], indexing="ij")
    tube = ((ii * 0.5 - 15) ** 2 + (jj * 0.5 - 15) ** 2) <= r_mm ** 2          # axis along z at x=y=15 mm
    img = nib.Nifti1Image(tube.astype(np.uint8), aff); img.set_qform(aff, code=1); img.set_sform(aff, code=1)
    nib.save(img, str(tmp_path / "lumen.nii.gz"))
    pts = np.array([[15, 15, z] for z in np.linspace(5, 35, 31)])
    r, frac0 = slicer_import.radii_from_mask(pts, str(tmp_path / "lumen.nii.gz"))
    assert frac0 == 0 and abs(r[15] - r_mm) < 0.6                               # within ~1 voxel
