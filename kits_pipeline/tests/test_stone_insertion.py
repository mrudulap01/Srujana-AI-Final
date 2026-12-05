"""Tests for core.stone_insertion (synthetic stone containment, metadata, HU check, and UI labeling)."""

from __future__ import annotations

import json
from pathlib import Path
import sys

import numpy as np
from streamlit.testing.v1 import AppTest
import trimesh

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from core.io_loader import load_nifti
from core.package_builder import build_patient_model_package
from core.segmentation import load_and_align_mask
from core.stone_insertion import (
    SYNTHETIC_STONE_SCHEMA_PROVENANCE,
    find_stone_candidates_hu,
    insert_synthetic_stone_into_package,
    points_inside_mesh,
)


def test_insert_synthetic_stone_into_package_and_containment(tmp_path: Path) -> None:
    """Verify synthetic stone_001.glb is ~8mm, watertight, positive volume, inside kidney_left, and Contract 3 valid."""
    pkg_dir = tmp_path / "patient_model"
    build_patient_model_package(
        ct_path=PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz",
        mask_path=PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz",
        output_dir=pkg_dir,
    )
    res = insert_synthetic_stone_into_package(pkg_dir, diameter_mm=8.0, seed=42)

    stone_scene = trimesh.load(pkg_dir / "stone_001.glb")
    kleft_scene = trimesh.load(pkg_dir / "kidney_left.glb")
    stone_mesh = stone_scene.geometry["stone_001"]
    kleft_mesh = kleft_scene.geometry["kidney_left"]

    assert stone_mesh.is_watertight is True
    assert float(stone_mesh.volume) > 0.0
    bbox_mm = (stone_mesh.bounds[1] - stone_mesh.bounds[0]) * 1000.0
    mean_diam_mm = float(np.mean(bbox_mm))
    assert 6.5 <= mean_diam_mm <= 9.5

    # Every single vertex of stone_001 must be strictly inside kidney_left
    assert np.all(points_inside_mesh(kleft_mesh, stone_mesh.vertices))

    meta = json.loads((pkg_dir / "metadata.json").read_text(encoding="utf-8"))
    assert meta["is_synthetic"] is True
    assert "SYNTHETIC" in meta["data_warning"]
    assert len(meta["limitations"]) >= 4

    by_id = {s["id"]: s for s in meta["structures"]}
    s_meta = by_id["stone_001"]
    assert s_meta["type"] == "stone"
    assert s_meta["side"] == "left"
    assert s_meta["provenance"] == SYNTHETIC_STONE_SCHEMA_PROVENANCE
    assert s_meta["patient_specific"] is False
    assert s_meta["validated"] is False
    assert s_meta["measurements"]["volume_mm3"] > 0
    assert s_meta["measurements"]["parent_kidney"] == "kidney_left"
    assert s_meta["mesh_stats"]["watertight"] is True
    assert res["stone_diagnostics"]["all_vertices_inside_kidney_left"] is True


def test_find_stone_candidates_hu_on_real_kits23_sample() -> None:
    """Verify threshold-only HU >= 300 candidate check runs honestly on KiTS23 case_00064."""
    ct_vol = load_nifti(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz")
    mask_vol, _, _ = load_and_align_mask(
        PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz",
        ct_vol,
    )
    cand = find_stone_candidates_hu(ct_vol, mask_vol, hu_threshold=300.0, kidney_label_ids=(1,))
    assert cand["kidney_voxels"] == 113698
    assert cand["kidney_hu_max"] == 239.0
    assert cand["candidate_voxels"] == 0
    assert cand["num_components"] == 0
    assert "NOT validated stone detection" in cand["note"]


def test_app_ui_synthetic_stone_labeled_everywhere() -> None:
    """Verify app.py labels synthetic stone clearly in sidebar, warning banner, and stats."""
    at = AppTest.from_file(str(PROJECT_ROOT / "app.py"), default_timeout=60)
    at.run()
    assert not at.exception

    [b for b in at.button if "Load sample case" in b.label][0].click()
    at.run()
    assert not at.exception

    synth_chk = [c for c in at.checkbox if "SYNTHETIC" in c.label][0]
    synth_chk.set_value(True)
    at.run()
    [b for b in at.button if b.label == "Generate 3D Model"][0].click()
    at.run()
    assert not at.exception
    assert "stone_001 (SYNTHETIC)" in at.session_state["meshes"]
    assert any("SYNTHETIC" in w.value and "not a patient finding" in w.value for w in at.warning)
