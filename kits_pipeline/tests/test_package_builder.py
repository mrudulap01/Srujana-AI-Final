"""Tests for core.package_builder creating a Contract 2/3 glTF patient_model/ package."""

from __future__ import annotations

import json
from pathlib import Path
import sys

import numpy as np
import trimesh

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from core.io_loader import load_nifti
from core.meshing import KITS23_LABELS, mesh_from_mask
from core.package_builder import (
    _split_bilateral_kidney_masks,
    build_patient_model_package,
    lps_mm_to_gltf_m,
    lps_mm_to_ras_mm,
    ras_mm_to_glb_m,
)
from core.segmentation import load_and_align_mask


def test_patient_model_package_glbs_and_metadata(tmp_path: Path) -> None:
    """Build patient_model/ from real KiTS23 sample and verify Contract 2/3 GLBs and metadata."""
    out_dir = tmp_path / "patient_model"
    res = build_patient_model_package(
        ct_path=PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz",
        mask_path=PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz",
        output_dir=out_dir,
    )

    expected_files = {"kidney_left.glb", "kidney_right.glb", "tumor.glb", "cyst.glb", "metadata.json"}
    actual_files = {p.name for p in out_dir.iterdir()}
    assert actual_files == expected_files

    meta = json.loads((out_dir / "metadata.json").read_text(encoding="utf-8"))
    assert meta["schema_version"] == "1.0"
    assert meta["is_synthetic"] is False
    assert meta["patient_id"] == "ST-K064"
    assert meta["study_id"] == "STUDY-K064"
    assert meta["source_ct"]["source_dataset_case"] == "KiTS23 case_00064 (public, de-identified, demonstration only)"
    assert meta["coordinate_system"]["source"] == "NIfTI RAS+ mm"
    assert meta["coordinate_system"]["units"] == "metres"
    assert len(meta["coordinate_system"]["model_centroid_m"]) == 3
    assert meta["source_ct"]["volume_file"] == "imaging.nii.gz"
    assert meta["source_ct"]["voxel_spacing_mm"] == [5.0, 0.703125, 0.703125]
    assert meta["source_ct"]["shape_voxels"] == [512, 512, 53]
    assert {item["type"] for item in meta["not_available"]} == {"ureter", "renal_pelvis", "calyx"}
    assert len(meta["limitations"]) >= 4

    assert isinstance(meta["structures"], list)
    by_id = {s["id"]: s for s in meta["structures"]}
    assert set(by_id.keys()) == {"kidney_left", "kidney_right", "tumor", "cyst"}

    reloaded_centroids: dict[str, np.ndarray] = {}
    for struct_name in ("kidney_left", "kidney_right", "tumor", "cyst"):
        struct_meta = by_id[struct_name]
        assert struct_meta["provenance"] == "expert_annotation"
        assert struct_meta["patient_specific"] is True
        assert struct_meta["validated"] is False
        assert set(struct_meta["measurements"].keys()) >= {
            "volume_mm3",
            "centroid_mm",
            "bbox_min_mm",
            "bbox_max_mm",
        }
        assert set(struct_meta["mesh_stats"].keys()) >= {"vertices", "faces", "watertight"}

        scene = trimesh.load(out_dir / f"{struct_name}.glb")
        assert isinstance(scene, trimesh.Scene)
        assert struct_name in scene.geometry
        geom = scene.geometry[struct_name]

        # Signed volume > 0 and watertight
        assert geom.is_watertight is True
        assert float(geom.volume) > 0.0

        # Bounding box in metres must be physically plausible
        bbox_m = geom.bounds[1] - geom.bounds[0]
        max_dim_m = float(np.max(bbox_m))
        if struct_name.startswith("kidney_"):
            assert 0.07 <= max_dim_m <= 0.16, f"Unexpected {struct_name} bbox_m={bbox_m}"
            vol_ml = float(geom.volume) * 1e6
            assert 125.0 <= vol_ml <= 160.0, f"Unexpected {struct_name} volume {vol_ml} mL"
        elif struct_name == "tumor":
            assert 0.01 <= max_dim_m <= 0.05, f"Unexpected tumor bbox_m={bbox_m}"
        else:
            assert 0.01 <= max_dim_m <= 0.25

        reloaded_centroids[struct_name] = np.asarray(geom.centroid, dtype=np.float64)

    # glTF +X = patient left -> kidney_left centroid must be on +X and exceed kidney_right centroid X
    assert reloaded_centroids["kidney_left"][0] > 0.0
    assert reloaded_centroids["kidney_left"][0] > reloaded_centroids["kidney_right"][0]
    assert res["output_dir"] == str(out_dir)


def test_uncentred_glb_equals_old_centred_plus_offset(tmp_path: Path) -> None:
    """Prove uncentred GLB (RAS -> glb = (-x_R, z_S, y_A)*0.001) equals old centred GLB + offset (no mirroring)."""
    ct_path = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz"
    mask_path = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz"

    out_dir = tmp_path / "patient_model_uncentred"
    build_patient_model_package(ct_path=ct_path, mask_path=mask_path, output_dir=out_dir)

    ct_vol = load_nifti(ct_path)
    aligned_mask, _, label_map = load_and_align_mask(mask_path, reference_volume=ct_vol, label_names=KITS23_LABELS)
    int_arr = np.rint(aligned_mask.array).astype(np.int32, copy=False)

    split_kidneys = _split_bilateral_kidney_masks(int_arr == 1, aligned_mask, min_component_voxels=5)
    lps_meshes: dict[str, trimesh.Trimesh] = {}
    for name, m in [
        ("kidney_left", split_kidneys["kidney_left"]),
        ("kidney_right", split_kidneys["kidney_right"]),
        ("tumor", int_arr == 2),
        ("cyst", int_arr == 3),
    ]:
        mesh, _ = mesh_from_mask(
            mask_bool=m,
            spacing=aligned_mask.spacing,
            origin=aligned_mask.origin,
            direction=aligned_mask.direction,
            smoothing_iters=10,
            decimate_ratio=0.5,
            min_component_voxels=5,
            keep_all_components=True,
        )
        lps_meshes[name] = mesh

    # Legacy centering offset = combined kidney centroid in LPS mm
    combined_kidney = trimesh.util.concatenate([lps_meshes["kidney_left"], lps_meshes["kidney_right"]])
    center_lps_mm = np.asarray(combined_kidney.centroid, dtype=np.float64)
    offset_gltf_m = lps_mm_to_gltf_m(center_lps_mm.reshape(1, 3), center_offset_lps_mm=None)[0]

    for name, mesh_lps in lps_meshes.items():
        old_centred_m = lps_mm_to_gltf_m(mesh_lps.vertices, center_offset_lps_mm=center_lps_mm)
        expected_uncentred_m = ras_mm_to_glb_m(lps_mm_to_ras_mm(mesh_lps.vertices))

        # Exact mathematical equivalence: old_centred + offset_gltf == new_uncentred
        assert np.allclose(old_centred_m + offset_gltf_m, expected_uncentred_m, atol=1e-12)

        # Also verify against the exported & reloaded GLB vertex coordinates (float32 GLB tolerance)
        reloaded = trimesh.load(out_dir / f"{name}.glb").geometry[name]
        assert np.allclose(
            np.sort(old_centred_m + offset_gltf_m, axis=0),
            np.sort(np.asarray(reloaded.vertices, dtype=np.float64), axis=0),
            atol=1e-5,
        )
        assert float(reloaded.volume) > 0.0
