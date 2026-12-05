import json
import os
import shutil
import subprocess
import sys
import zipfile

import jsonschema
import nibabel as nib
import numpy as np
import pytest

from conftest import ROOT
from surgitwin_recon.package import build_package


def _zip_meta(path):
    with zipfile.ZipFile(path) as z:
        return json.loads(z.read("metadata.json")), z.namelist()


@pytest.fixture(scope="module")
def strict_zip(case, tmp_path_factory):
    out = str(tmp_path_factory.mktemp("z") / "patient_model.zip")
    build_package(case, out)
    return out


def test_strict_zip_has_only_metadata_and_bare_glbs(strict_zip, case):
    meta, names = _zip_meta(strict_zip)
    assert sorted(names) == sorted(["metadata.json"] + [s["file"] for s in meta["structures"]])
    assert all("/" not in n and "\\" not in n for n in names)          # bare names, no folders
    assert all(n == "metadata.json" or n.endswith(".glb") for n in names)
    assert "centerlines_file" not in meta                             # metadata must not reference absent files
    ct_meta = json.load(open(os.path.join(case, "ct_metadata.json")))
    assert meta["patient_id"] == ct_meta["patient_id"] and meta["study_id"] == ct_meta["study_id"]
    schema = json.load(open(os.path.join(ROOT, "schemas", "model_package_metadata.schema.json")))
    jsonschema.validate(meta, schema)
    with zipfile.ZipFile(strict_zip) as z:
        assert z.testzip() is None
        for n in names:
            if n.endswith(".glb"):
                assert z.read(n)[:4] == b"glTF"


def test_stone_measurements_member1_needs(strict_zip):
    meta, _ = _zip_meta(strict_zip)
    stones = [s for s in meta["structures"] if s["type"] == "stone"]
    assert stones
    for s in stones:
        m = s["measurements"]
        assert m["volume_mm3"] > 0 and m["max_diameter_mm"] > 0 and isinstance(m["mean_hu"], float)
        assert len(m["centroid_mm"]) == 3 and m["parent_kidney"] in ("kidney_right", "kidney_left")
        assert s["side"] == m["parent_kidney"].split("_")[1]


def test_with_centerlines_adds_exactly_that_file(case, tmp_path):
    out = str(tmp_path / "pm.zip")
    meta = build_package(case, out, include_centerlines=True)
    _, names = _zip_meta(out)
    assert "centerlines.json" in names and meta["centerlines_file"] == "centerlines.json"
    with zipfile.ZipFile(out) as z:
        c = json.loads(z.read("centerlines.json"))
    assert (c["patient_id"], c["study_id"]) == (meta["patient_id"], meta["study_id"])


def _member1_style_case(case, dst, patient_id="ST-P-SYN-M1"):
    """A processed/ folder like Member 1's: no gt/, own IDs, no is_synthetic flag, per_slice slope, extra keys."""
    shutil.copytree(case, dst, ignore=shutil.ignore_patterns("gt"))
    m = json.load(open(os.path.join(dst, "ct_metadata.json")))
    m.pop("is_synthetic", None); m.pop("data_warning", None)
    m["patient_id"] = patient_id
    m["hu_rescale"]["slope"] = "per_slice"
    m["scan"] = {"contrast_phase": "non_contrast", "slice_thickness_mm": 2.0, "kernel": "B30f"}
    m["pipeline_version"] = "member1-x.y"
    json.dump(m, open(os.path.join(dst, "ct_metadata.json"), "w"))


def test_member1_style_folder_ids_follow_their_metadata(case, tmp_path):
    dst = str(tmp_path / "STUDY-SYN-001" / "processed")
    _member1_style_case(case, dst)
    gt = os.path.join(case, "gt")
    out = str(tmp_path / "pm.zip")
    meta = build_package(dst, out, gt_dir=gt, force_synthetic=True)
    assert meta["patient_id"] == "ST-P-SYN-M1" and meta["study_id"] == "STUDY-SYN-001"
    assert meta["is_synthetic"] is True
    assert {s["provenance"] for s in meta["structures"] if s["type"] == "kidney"} == {"synthetic_ground_truth"}
    assert meta["source_ct"]["contrast_phase"] == "non_contrast"
    assert sum(s["type"] == "stone" for s in meta["structures"]) == 3


def test_real_data_without_kidney_masks_is_refused(case, tmp_path):
    dst = str(tmp_path / "p")
    _member1_style_case(case, dst)
    with pytest.raises(ValueError, match="kidney-masks"):
        build_package(dst, str(tmp_path / "x.zip"))        # not flagged synthetic, no masks => no silent fake


def test_id_override(case, tmp_path):
    out = str(tmp_path / "pm.zip")
    build_package(case, out, patient_id="ST-P001", study_id="STUDY-001")
    meta, _ = _zip_meta(out)
    assert (meta["patient_id"], meta["study_id"]) == ("ST-P001", "STUDY-001")


def test_oblique_delivery_is_rejected_before_any_meshing(case, tmp_path):
    dst = str(tmp_path / "ob")
    shutil.copytree(case, dst)
    img = nib.load(os.path.join(dst, "ct_volume.nii.gz"))
    a = img.affine.copy(); th = np.deg2rad(8)
    a[:3, :3] = np.array([[1, 0, 0], [0, np.cos(th), -np.sin(th)], [0, np.sin(th), np.cos(th)]]) @ a[:3, :3]   # a true rotation (R @ zooms), not a shear
    b = nib.Nifti1Image(np.asanyarray(img.dataobj), a); b.set_qform(a, code=1); b.set_sform(a, code=1)
    nib.save(b, os.path.join(dst, "ct_volume.nii.gz"))
    m = json.load(open(os.path.join(dst, "ct_metadata.json"))); m["affine_ras"] = a.tolist()
    json.dump(m, open(os.path.join(dst, "ct_metadata.json"), "w"))
    with pytest.raises(ValueError, match="oblique"):
        build_package(dst, str(tmp_path / "x.zip"))


def test_validator_accepts_v11_metadata_variants(case, tmp_path):
    from surgitwin_recon import ct_validation
    dst = str(tmp_path / "v")
    _member1_style_case(case, dst)
    problems, _ = ct_validation.validate(dst)
    assert problems == []
    m = json.load(open(os.path.join(dst, "ct_metadata.json"))); m["hu_rescale"]["slope"] = "varies"
    json.dump(m, open(os.path.join(dst, "ct_metadata.json"), "w"))
    assert any("per_slice" in p for p in ct_validation.validate(dst)[0])


def test_example_centerline_spec_runs(tmp_path):
    out = str(tmp_path / "c.json")
    subprocess.check_call([sys.executable, os.path.join(ROOT, "tools", "build_centerlines.py"),
                           os.path.join(ROOT, "examples", "centerline_spec_example", "spec.json"), "--out", out],
                          stdout=subprocess.DEVNULL)
    d = json.load(open(out))
    from surgitwin_recon import centerline
    assert centerline.validate_document(d)[0] == []
    u = d["sides"]["right"]["ureter"]
    assert [g["provenance"] for g in u["provenance_segments"]] == ["generic_supplement", "manually_corrected"]
