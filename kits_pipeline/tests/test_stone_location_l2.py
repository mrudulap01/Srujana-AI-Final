"""Tests for L2: configurable stone_calyx, deterministic auto-selection, truncation, and containment."""

from __future__ import annotations

import json
from pathlib import Path
import sys

import numpy as np
import pytest
import trimesh

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from core.m2_generic import centerline as m2_centerline
from core.meshing import KITS23_LABELS
from core.package_builder import build_patient_model_package, validate_package_metadata
from core.stone_insertion import _kidney_surface_tree, points_inside_mesh
from core.volume import Volume

SAMPLE_CT = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz"
SAMPLE_MASK = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz"


def _make_kidney_pair() -> tuple[Volume, Volume]:
    """Create a realistic human-scale (~100x60x50 mm) bilateral kidney phantom for fast multi-study L2 tests."""
    shape = (56, 48, 84)  # (z, y, x) at 2 mm spacing
    ct = np.full(shape, -100.0, dtype=np.float32)
    mask = np.zeros(shape, dtype=np.int32)
    zz, yy, xx = np.ogrid[:56, :48, :84]
    kl = (((xx - 62) / 14.0) ** 2 + ((yy - 24) / 15.0) ** 2 + ((zz - 28) / 22.0) ** 2) <= 1.0
    kr = (((xx - 22) / 14.0) ** 2 + ((yy - 24) / 15.0) ** 2 + ((zz - 28) / 22.0) ** 2) <= 1.0
    ct[kl | kr] = 45.0
    mask[kl | kr] = 1
    vol = Volume(array=ct, spacing=(2.0, 2.0, 2.0), origin=(0.0, 0.0, 0.0), direction=np.eye(3), modality="CT")
    mvol = Volume(array=mask, spacing=(2.0, 2.0, 2.0), origin=(0.0, 0.0, 0.0), direction=np.eye(3), modality="SEG")
    return vol, mvol


@pytest.fixture(scope="module")
def kits64_volumes():
    if not SAMPLE_CT.is_file() or not SAMPLE_MASK.is_file():
        pytest.skip("KiTS23 sample not present under data/sample")
    from core.io_loader import load_nifti
    from core.segmentation import load_and_align_mask

    vol = load_nifti(SAMPLE_CT)
    mask, _, _ = load_and_align_mask(SAMPLE_MASK, vol, label_names=KITS23_LABELS)
    return vol, mask


def test_auto_stone_calyx_varies_across_8_studies_and_validates(tmp_path: Path) -> None:
    vol, mask = _make_kidney_pair()
    study_ids = [f"STUDY-L2-{i:03d}" for i in range(8)]
    chosen_calyces: set[str] = set()

    for sid in study_ids:
        out_dir = tmp_path / sid
        res = build_patient_model_package(
            volume=vol,
            labelmap_volume=mask,
            label_names=KITS23_LABELS,
            out_dir=out_dir,
            patient_id="ST-L2",
            study_id=sid,
            source_description="L2 multi-study stone test",
            provenance_for_labels="expert_annotation",
            insert_synthetic_stone=True,
            add_generic_centerlines=True,
            smoothing_iters=4,
            decimate_ratio=0.3,
            stone_calyx="auto",
        )
        meta = res["metadata"]
        assert validate_package_metadata(meta) == []

        cl_doc = json.loads((out_dir / "centerlines.json").read_text(encoding="utf-8"))
        probs, _ = m2_centerline.validate_document(cl_doc)
        assert probs == []

        targets = [c for c in cl_doc["sides"]["left"]["calyces"] if c.get("target_stone") == "stone_001"]
        assert len(targets) == 1
        cal = targets[0]
        chosen_calyces.add(cal["id"])

        # Calyx path must end at the stone GLB centroid
        stone_mesh = trimesh.load(out_dir / "stone_001.glb", force="mesh")
        stone_center = np.asarray(stone_mesh.centroid, dtype=np.float64)
        calyx_end = np.asarray(cal["points_m"][-1], dtype=np.float64)
        assert np.linalg.norm(calyx_end - stone_center) < 0.001

        # Stone centre must be inside kidney_left with margin >= stone radius + 1 mm
        k_mesh = trimesh.load(out_dir / "kidney_left.glb", force="mesh")
        assert bool(points_inside_mesh(k_mesh, [stone_center])[0])
        assert bool(np.all(points_inside_mesh(k_mesh, stone_mesh.vertices)))
        stone_entry = next(s for s in meta["structures"] if s["id"] == "stone_001")
        equiv_r_m = ((3.0 * float(stone_entry["measurements"]["volume_mm3"]) / (4.0 * np.pi)) ** (1.0 / 3.0)) / 1000.0
        surf_dist_m = float(_kidney_surface_tree(k_mesh).query(stone_center)[0])
        assert surf_dist_m >= equiv_r_m + 0.001 - 1e-4

    assert len(chosen_calyces) >= 2


def test_explicit_calyx_and_seed_reproducibility_kits64(tmp_path: Path, kits64_volumes) -> None:
    vol, mask = kits64_volumes
    for calyx in ("upper", "middle", "lower"):
        d1 = tmp_path / f"{calyx}_1"
        r1 = build_patient_model_package(
            volume=vol,
            labelmap_volume=mask,
            label_names=KITS23_LABELS,
            out_dir=d1,
            patient_id="ST-L2",
            study_id="STUDY-SEED-01",
            source_description="L2 explicit calyx test",
            provenance_for_labels="expert_annotation",
            insert_synthetic_stone=True,
            add_generic_centerlines=True,
            stone_calyx=calyx,
            stone_seed=12345,
        )
        assert validate_package_metadata(r1["metadata"]) == []
        s1 = next(s for s in r1["metadata"]["structures"] if s["id"] == "stone_001")
        assert s1["segmentation"]["parameters"]["stone_calyx"] == calyx

        cl_doc = json.loads((d1 / "centerlines.json").read_text(encoding="utf-8"))
        probs, _ = m2_centerline.validate_document(cl_doc)
        assert probs == []
        targeted = [c["id"] for c in cl_doc["sides"]["left"]["calyces"] if c.get("target_stone") == "stone_001"]
        assert targeted == [f"calyx_{calyx}_left"]

        k_mesh = trimesh.load(d1 / "kidney_left.glb", force="mesh")
        stone_mesh = trimesh.load(d1 / "stone_001.glb", force="mesh")
        stone_center = np.asarray(stone_mesh.centroid, dtype=np.float64)
        assert bool(points_inside_mesh(k_mesh, [stone_center])[0])
        assert bool(np.all(points_inside_mesh(k_mesh, stone_mesh.vertices)))

    # Reproducibility check for identical study_id + seed
    d2 = tmp_path / "lower_2"
    r2 = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=KITS23_LABELS,
        out_dir=d2,
        patient_id="ST-L2",
        study_id="STUDY-SEED-01",
        source_description="L2 explicit calyx test",
        provenance_for_labels="expert_annotation",
        insert_synthetic_stone=True,
        add_generic_centerlines=True,
        stone_calyx="lower",
        stone_seed=12345,
    )
    assert (tmp_path / "lower_1" / "stone_001.glb").read_bytes() == (d2 / "stone_001.glb").read_bytes()
    assert r2["metadata"]["structures"][-1]["measurements"] == r1["metadata"]["structures"][-1]["measurements"]
