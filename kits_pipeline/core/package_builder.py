"""Build a self-contained glTF (.glb + metadata.json) patient_model package from CT + mask."""

from __future__ import annotations

import datetime as dt
import json
from pathlib import Path
from typing import Any, Mapping

import numpy as np
from scipy import ndimage
from scipy.spatial import ConvexHull, distance
import trimesh

from core.export import export_mesh, get_structure_color
from core.io_loader import load_dicom_series, load_nifti
from core.meshing import KITS23_LABELS, mesh_from_mask
from core.segmentation import load_and_align_mask
from core.volume import Volume

SCHEMA_VERSION = "1.0"
VALID_PROVENANCES = (
    "expert_annotation",
    "ai_generated",
    "manually_corrected",
    "threshold_derived",
    "synthetic_ground_truth",
    "generic_supplement",
    "synthetic_inserted",
)
PATIENT_SPECIFIC_PROVENANCES = ("expert_annotation", "ai_generated", "manually_corrected")
DEFAULT_V11_SCHEMA_PATH = (
    Path(__file__).resolve().parents[2]
    / "docs"
    / "schema_proposal"
    / "model_package_metadata.schema.v1.1.json"
)
GENERIC_CENTERLINES_LIMITATION = (
    "Collecting system is a GENERIC PLACEHOLDER (centerlines only, no lumen mesh, radii not measured) "
    "fitted inside the kidney masks and is not derived from the CT."
)


def _ras_affine_xyz_for_volume(volume: Volume) -> np.ndarray:
    """Build 4x4 (ix, iy, iz) -> RAS+ mm affine matching lps_mm_to_ras_mm(voxel_to_physical)."""
    lps_to_ras = np.diag([-1.0, -1.0, 1.0])
    affine = np.eye(4, dtype=np.float64)
    affine[:3, :3] = lps_to_ras @ np.asarray(volume.direction, dtype=np.float64).reshape(3, 3) @ np.diag(volume.spacing)
    affine[:3, 3] = lps_to_ras @ np.asarray(volume.origin, dtype=np.float64)
    return affine


def lps_mm_to_ras_mm(verts_lps_mm: np.ndarray) -> np.ndarray:
    """Convert SimpleITK/DICOM LPS coordinates (mm) to RAS+ coordinates (mm).

    Mapping (proper 180-degree rotation around +Z, det = +1, no mirroring):
        x_R = -Lx
        y_A = -Py
        z_S =  Sz
    """
    pts = np.asarray(verts_lps_mm, dtype=np.float64)
    return np.column_stack((-pts[:, 0], -pts[:, 1], pts[:, 2]))


def ras_mm_to_glb_m(verts_ras_mm: np.ndarray) -> np.ndarray:
    """Convert RAS+ coordinates (mm) to uncentred glTF 2.0 coordinates (+Y up, metres).

    Contract 2 formula (proper rotation, det = +1):
        glb = (-x_R, z_S, y_A) * 0.001
    """
    ras = np.asarray(verts_ras_mm, dtype=np.float64)
    return np.column_stack((-ras[:, 0], ras[:, 2], ras[:, 1])) * 0.001


def glb_m_to_ras_mm(verts_glb_m: np.ndarray) -> np.ndarray:
    """Invert ``ras_mm_to_glb_m`` from glTF metres back to RAS+ millimetres."""
    glb = np.asarray(verts_glb_m, dtype=np.float64)
    return np.column_stack((-glb[:, 0], glb[:, 2], glb[:, 1])) * 1000.0


def ras_mm_to_unity_m(verts_ras_mm: np.ndarray) -> np.ndarray:
    """Convert RAS+ coordinates (mm) to Unity world metres after glTFast >= 4.0 X-inversion."""
    ras = np.asarray(verts_ras_mm, dtype=np.float64)
    return np.column_stack((ras[:, 0], ras[:, 2], ras[:, 1])) * 0.001


def lps_mm_to_gltf_m(
    verts_lps_mm: np.ndarray,
    center_offset_lps_mm: np.ndarray | None = None,
) -> np.ndarray:
    """Convert LPS coordinates (mm) to glTF coordinates (right-handed, +Y up, metres).

    When ``center_offset_lps_mm`` is None (Contract 2 default), this converts LPS -> RAS+
    via ``(-Lx, -Py, Sz)`` and applies ``glb = (-x_R, z_S, y_A) * 0.001`` with no recentring.
    """
    pts = np.asarray(verts_lps_mm, dtype=np.float64)
    if center_offset_lps_mm is not None:
        pts = pts - np.asarray(center_offset_lps_mm, dtype=np.float64)
    return ras_mm_to_glb_m(lps_mm_to_ras_mm(pts))


def _max_diameter_mm(mesh: trimesh.Trimesh) -> float:
    """Compute maximum pairwise vertex distance (mm) using the convex hull when available."""
    pts = np.asarray(mesh.vertices, dtype=np.float64)
    if len(pts) < 2:
        return 0.0
    try:
        pts = pts[ConvexHull(pts).vertices]
    except Exception:
        pass
    return float(distance.pdist(pts).max())


def _structure_type_and_side(struct_name: str) -> tuple[str, str]:
    """Map exported structure identifier to Contract 3 ``type`` and ``side``."""
    lower = struct_name.lower()
    if lower == "kidney_left":
        return "kidney", "left"
    if lower == "kidney_right":
        return "kidney", "right"
    if lower == "kidney_cyst_left":
        return "cyst", "left"
    if lower == "kidney_cyst_right":
        return "cyst", "right"
    if lower in ("tumor", "cyst", "ureter", "renal_pelvis", "calyx", "kidney"):
        return lower, "unknown"
    if lower.startswith("stone"):
        return "stone", "unknown"
    side = "left" if lower.endswith("_left") else ("right" if lower.endswith("_right") else "unknown")
    return "other", side


def _split_bilateral_kidney_masks(
    kidney_mask: np.ndarray,
    mask_volume: Volume,
    min_component_voxels: int,
) -> dict[str, np.ndarray]:
    """Split combined kidney label into ``kidney_left`` and ``kidney_right`` via LPS X centroid.

    In LPS patient coordinates, +X points toward the patient's left side.
    """
    labeled, num_features = ndimage.label(kidney_mask, structure=np.ones((3, 3, 3), dtype=int))
    if num_features == 0:
        return {}

    counts = np.bincount(labeled.ravel())
    counts[0] = 0
    valid_ids = [int(cid) for cid in np.where(counts >= max(1, min_component_voxels))[0]]
    if not valid_ids:
        return {}

    comp_lps_x: dict[int, float] = {}
    for cid in valid_ids:
        zyx = np.argwhere(labeled == cid).mean(axis=0)
        ijk = np.array([[zyx[2], zyx[1], zyx[0]]], dtype=np.float64)
        lps = mask_volume.voxel_to_physical(ijk)[0]
        comp_lps_x[cid] = float(lps[0])

    if len(valid_ids) == 1:
        cid = valid_ids[0]
        name = "kidney_left" if comp_lps_x[cid] >= 0.0 else "kidney_right"
        return {name: labeled == cid}

    # Use the two largest components to establish the left/right anatomical midline in LPS X
    top_two = sorted(valid_ids, key=lambda c: int(counts[c]), reverse=True)[:2]
    mid_x = 0.5 * (comp_lps_x[top_two[0]] + comp_lps_x[top_two[1]])

    left_ids = [cid for cid in valid_ids if comp_lps_x[cid] >= mid_x]
    right_ids = [cid for cid in valid_ids if comp_lps_x[cid] < mid_x]

    out: dict[str, np.ndarray] = {}
    if left_ids:
        out["kidney_left"] = np.isin(labeled, left_ids)
    if right_ids:
        out["kidney_right"] = np.isin(labeled, right_ids)
    return out


def _load_ct_volume(ct_path: Path) -> Volume:
    """Load CT from either NIfTI (.nii/.nii.gz) or DICOM folder/zip."""
    if ct_path.is_dir() or ct_path.suffix.lower() == ".zip":
        return load_dicom_series(ct_path)
    return load_nifti(ct_path)


def validate_package_metadata(
    metadata: Mapping[str, Any],
    schema_path: str | Path | None = None,
) -> list[str]:
    """Validate package metadata against schema v1.1 and return human-readable error strings."""
    import jsonschema
    from jsonschema import Draft202012Validator

    spath = Path(schema_path) if schema_path is not None else DEFAULT_V11_SCHEMA_PATH
    if not spath.is_file():
        return [f"Schema file not found at '{spath}'."]
    try:
        schema = json.loads(spath.read_text(encoding="utf-8"))
        Draft202012Validator.check_schema(schema)
        validator = Draft202012Validator(schema)
        errs = sorted(validator.iter_errors(dict(metadata)), key=lambda e: list(e.path))
    except (OSError, json.JSONDecodeError, jsonschema.SchemaError) as exc:
        return [f"Could not load schema '{spath}': {exc}"]

    out: list[str] = []
    for err in errs:
        loc = ".".join(str(x) for x in err.path) or "<root>"
        out.append(f"{loc}: {err.message}")
    return out


def _resolve_provenance(
    struct_name: str,
    lbl_id: int,
    provenance_for_labels: str | Mapping[Any, str],
) -> str:
    """Resolve and validate schema provenance for a structure."""
    if isinstance(provenance_for_labels, str):
        prov = provenance_for_labels.strip()
    elif isinstance(provenance_for_labels, Mapping):
        prov = str(
            provenance_for_labels.get(struct_name)
            or provenance_for_labels.get(lbl_id)
            or provenance_for_labels.get("default", "")
        ).strip()
    else:
        raise ValueError("provenance_for_labels must be a string or mapping.")

    if prov not in VALID_PROVENANCES:
        raise ValueError(
            f"Invalid provenance {prov!r} for '{struct_name}'. Allowed: {', '.join(VALID_PROVENANCES)}."
        )
    return prov


def _build_package_from_volumes(
    volume: Volume,
    labelmap_volume: Volume,
    label_names: Mapping[int, str] | None,
    out_dir: str | Path,
    patient_id: str,
    study_id: str,
    source_description: str,
    provenance_for_labels: str | Mapping[Any, str],
    insert_synthetic_stone: bool = False,
    add_generic_centerlines: bool = False,
    *,
    smoothing_iters: int = 10,
    decimate_ratio: float = 0.5,
    min_component_voxels: int = 5,
    stone_calyx: str = "auto",
    stone_seed: int | None = None,
    include_tumor: bool = True,
    include_cyst: bool = True,
    notices: list[str] | None = None,
    source_volume_file: str | None = None,
    source_dataset_case: str | None = None,
) -> dict[str, Any]:
    """Core shared builder accepting aligned ``Volume`` and ``labelmap_volume``."""
    if volume is None or labelmap_volume is None:
        raise ValueError("Both CT volume and aligned labelmap volume are required.")
    if provenance_for_labels is None or provenance_for_labels == "":
        raise ValueError(
            "provenance_for_labels must be explicitly specified (never defaulted silently)."
        )
    if volume.shape_zyx != labelmap_volume.shape_zyx:
        raise ValueError(
            f"CT shape {volume.shape_zyx} and labelmap shape {labelmap_volume.shape_zyx} must match."
        )

    out_path = Path(out_dir)
    out_path.mkdir(parents=True, exist_ok=True)
    effective_labels = dict(label_names) if label_names is not None else {}
    pkg_notices = list(notices or [])

    int_arr = np.rint(labelmap_volume.array).astype(np.int32, copy=False)
    present_ids = [int(v) for v in np.unique(int_arr) if int(v) > 0]
    if not present_ids:
        raise ValueError("Segmentation mask contains no non-zero labels.")

    # Build per-structure boolean masks strictly from present labels
    structure_masks: list[tuple[str, int, np.ndarray]] = []
    has_explicit_lr = any(
        effective_labels.get(lid) in ("kidney_left", "kidney_right") for lid in present_ids
    )
    for lbl_id in present_ids:
        base_name = effective_labels.get(lbl_id, f"label_{lbl_id}")
        if not has_explicit_lr and base_name == "kidney":
            split_masks = _split_bilateral_kidney_masks(
                int_arr == lbl_id,
                labelmap_volume,
                min_component_voxels=min_component_voxels,
            )
            if not split_masks:
                pkg_notices.append(
                    f"Could not split combined kidney label {lbl_id} into left/right components."
                )
            elif len(split_masks) == 1:
                only_side = next(iter(split_masks))
                pkg_notices.append(
                    f"Only one kidney component ({only_side}) found while splitting label {lbl_id} by LPS X centroid."
                )
            for kname in ("kidney_left", "kidney_right"):
                if kname in split_masks and np.any(split_masks[kname]):
                    structure_masks.append((kname, lbl_id, split_masks[kname]))
        else:
            lbl_mask = int_arr == lbl_id
            if np.any(lbl_mask):
                structure_masks.append((base_name, lbl_id, lbl_mask))

    if not structure_masks:
        raise ValueError("No valid anatomical structure masks could be extracted.")

    operator_excluded: list[tuple[str, str]] = []
    filtered_masks: list[tuple[str, int, np.ndarray]] = []
    for struct_name, lbl_id, bool_mask in structure_masks:
        struct_type, _ = _structure_type_and_side(struct_name)
        if struct_type == "tumor" and not include_tumor:
            pkg_notices.append(f"{struct_name} excluded by operator.")
            operator_excluded.append((struct_name, struct_type))
            continue
        if struct_type == "cyst" and not include_cyst:
            pkg_notices.append(f"{struct_name} excluded by operator.")
            operator_excluded.append((struct_name, struct_type))
            continue
        filtered_masks.append((struct_name, lbl_id, bool_mask))

    structure_masks = filtered_masks
    if not structure_masks:
        raise ValueError("All extracted structures were excluded by operator settings.")

    # Extract metric LPS mm meshes using existing meshing logic
    kidney_masks_zyx: dict[str, np.ndarray] = {}
    for struct_name, _lbl_id, bool_mask in structure_masks:
        if struct_name in ("kidney_left", "kidney_right") and np.any(bool_mask):
            kidney_masks_zyx[struct_name] = np.asarray(bool_mask, dtype=bool)

    lps_meshes: dict[str, trimesh.Trimesh] = {}
    source_labels: dict[str, int] = {}

    for struct_name, lbl_id, bool_mask in structure_masks:
        try:
            mesh, _ = mesh_from_mask(
                mask_bool=bool_mask,
                spacing=labelmap_volume.spacing,
                origin=labelmap_volume.origin,
                direction=labelmap_volume.direction,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
                min_component_voxels=min_component_voxels,
                keep_all_components=True,
            )
        except ValueError as exc:
            pkg_notices.append(f"Skipped '{struct_name}' (label {lbl_id}): {exc}")
            continue
        lps_meshes[struct_name] = mesh
        source_labels[struct_name] = lbl_id

    if not lps_meshes:
        raise ValueError("No valid meshes could be extracted from the provided mask.")

    # Convert LPS mm -> RAS+ mm, then export uncentred glTF metres: glb = (-x_R, z_S, y_A) * 0.001
    ras_meshes: dict[str, trimesh.Trimesh] = {}
    gltf_meshes: dict[str, trimesh.Trimesh] = {}
    structures_list: list[dict[str, Any]] = []
    exported_files: list[Path] = []

    for struct_name, mesh_lps in lps_meshes.items():
        mesh_ras = mesh_lps.copy()
        mesh_ras.vertices = lps_mm_to_ras_mm(mesh_lps.vertices)
        if mesh_ras.is_watertight and mesh_ras.volume < 0.0:
            mesh_ras.invert()
        ras_meshes[struct_name] = mesh_ras

        mesh_gltf = mesh_ras.copy()
        mesh_gltf.vertices = ras_mm_to_glb_m(mesh_ras.vertices)
        if mesh_gltf.is_watertight and mesh_gltf.volume < 0.0:
            mesh_gltf.invert()
        gltf_meshes[struct_name] = mesh_gltf

        glb_bytes = export_mesh(mesh_gltf, "glb", name=struct_name)
        glb_path = out_path / f"{struct_name}.glb"
        glb_path.write_bytes(glb_bytes)
        exported_files.append(glb_path)

        struct_type, struct_side = _structure_type_and_side(struct_name)
        prov = _resolve_provenance(struct_name, source_labels[struct_name], provenance_for_labels)
        watertight = bool(mesh_ras.is_watertight)
        vol_mm3 = float(abs(mesh_ras.volume)) if watertight else 0.0
        tool_tag = "KiTS23" if "kits23" in source_description.lower() else source_description

        centroid_ras = np.asarray(mesh_ras.centroid, dtype=np.float64)
        centroid_unity = ras_mm_to_unity_m(centroid_ras.reshape(1, 3))[0]

        structures_list.append(
            {
                "id": struct_name,
                "type": struct_type,
                "side": struct_side,
                "file": glb_path.name,
                "provenance": prov,
                "patient_specific": prov in PATIENT_SPECIFIC_PROVENANCES,
                "validated": False,
                "segmentation": {
                    "method": f"{source_description} (label {int(source_labels[struct_name])})",
                    "tool_version": tool_tag,
                },
                "measurements": {
                    "volume_mm3": round(vol_mm3, 3),
                    "centroid_mm": [round(float(v), 3) for v in centroid_ras],
                    "centroid_unity_m": [round(float(v), 6) for v in centroid_unity],
                    "bbox_min_mm": [round(float(v), 3) for v in mesh_ras.bounds[0]],
                    "bbox_max_mm": [round(float(v), 3) for v in mesh_ras.bounds[1]],
                    "max_diameter_mm": round(_max_diameter_mm(mesh_ras), 3),
                },
                "mesh_stats": {
                    "vertices": int(len(mesh_gltf.vertices)),
                    "faces": int(len(mesh_gltf.faces)),
                    "watertight": bool(mesh_gltf.is_watertight),
                    "mesh_volume_mm3": round(vol_mm3, 3),
                    "smoothing": f"taubin(iters={smoothing_iters})",
                    "decimation_ratio": float(decimate_ratio),
                },
                "validation": None,
            }
        )

    is_synthetic = False
    limitations = [
        f"{source_description}: research prototype testing only; not for clinical diagnosis or surgical planning.",
        "Structures are unvalidated against an independent clinical study (validated is false).",
        "Kidney and pathology meshes do not provide a continuous, navigable urinary lumen (no ureter, renal pelvis, or calyces).",
        "No independent clinical or surgical simulation validation has been performed.",
    ]

    precomputed_sides: dict[str, Any] | None = None
    precomputed_warnings: list[str] = []
    precomputed_affine_ras: np.ndarray | None = None
    precomputed_shape_xyz: tuple[int, int, int] | None = None
    precomputed_k_masks_xyz: dict[str, np.ndarray] | None = None
    has_left = "kidney_left" in kidney_masks_zyx and "kidney_left" in ras_meshes
    has_right = "kidney_right" in kidney_masks_zyx and "kidney_right" in ras_meshes
    chosen_stone_target: tuple[str, str, float] | None = None  # (side, calyx_name, max_diam_mm)

    if insert_synthetic_stone:
        from core.stone_insertion import (
            KITS_SYNTHETIC_DATA_WARNING,
            SYNTHETIC_STONE_SCHEMA_PROVENANCE,
            generate_synthetic_stone_along_calyx,
            generate_synthetic_stone_inside_mesh,
            resolve_stone_calyx_and_seed,
        )
        if add_generic_centerlines and (has_left or has_right):
            from core.m2_generic import centerline as m2_centerline
            from core.m2_generic import generic_collecting_system as m2_generic_cs

            precomputed_affine_ras = _ras_affine_xyz_for_volume(labelmap_volume)
            precomputed_shape_xyz = (
                int(labelmap_volume.shape_zyx[2]),
                int(labelmap_volume.shape_zyx[1]),
                int(labelmap_volume.shape_zyx[0]),
            )
            precomputed_k_masks_xyz = {}
            for kname, has_side in (("kidney_right", has_right), ("kidney_left", has_left)):
                if has_side:
                    precomputed_k_masks_xyz[kname] = np.transpose(kidney_masks_zyx[kname], (2, 1, 0))
                else:
                    dummy = np.zeros(precomputed_shape_xyz, dtype=bool)
                    dx, dy, dz = (min(3, s) for s in precomputed_shape_xyz)
                    dummy[:dx, :dy, :dz] = True
                    precomputed_k_masks_xyz[kname] = dummy
            precomputed_sides, precomputed_warnings = m2_generic_cs.generate(
                precomputed_k_masks_xyz, [], precomputed_affine_ras, precomputed_shape_xyz
            )

            target_side = "left" if has_left else "right"
            target_kidney_id = f"kidney_{target_side}"
            kidney_target_glb_path = out_path / f"{target_kidney_id}.glb"
            kidney_target_mesh = (
                trimesh.load(kidney_target_glb_path, force="mesh")
                if kidney_target_glb_path.is_file()
                else gltf_meshes[target_kidney_id]
            )
            chosen_calyx, eff_seed = resolve_stone_calyx_and_seed(
                study_id=study_id,
                stone_calyx=stone_calyx,
                stone_seed=stone_seed,
            )
            calyx_id = f"calyx_{chosen_calyx}_{target_side}"
            calyx_entry = next(
                (c for c in precomputed_sides[target_side]["calyces"] if c["id"] == calyx_id),
                precomputed_sides[target_side]["calyces"][0],
            )
            calyx_pts_glb = np.asarray(calyx_entry["points_m"], dtype=np.float64)
            stone_mesh, stone_info = generate_synthetic_stone_along_calyx(
                kidney_target_mesh,
                calyx_pts_glb,
                diameter_units=8.0 / 1000.0,
                unit_scale_to_mm=1000.0,
                seed=eff_seed,
                kidney_id=target_kidney_id,
                calyx_name=chosen_calyx,
            )
        else:
            if "kidney_left" not in gltf_meshes:
                raise ValueError(
                    "Cannot insert synthetic test stone: 'kidney_left' was not found in the extracted structures."
                )
            target_kidney_id = "kidney_left"
            target_side = "left"
            # Load the exported float32 GLB so clearance/containment checks match the shipped mesh binary
            kidney_left_glb_path = out_path / "kidney_left.glb"
            kidney_left_mesh = (
                trimesh.load(kidney_left_glb_path, force="mesh")
                if kidney_left_glb_path.is_file()
                else gltf_meshes["kidney_left"]
            )
            eff_seed = 42 if stone_seed is None else int(stone_seed)
            chosen_calyx = "sinus"
            stone_mesh, stone_info = generate_synthetic_stone_inside_mesh(
                kidney_left_mesh,
                diameter_units=8.0 / 1000.0,
                unit_scale_to_mm=1000.0,
                seed=eff_seed,
                medial_low_x=True,
            )

        stone_glb_bytes = export_mesh(
            stone_mesh,
            "glb",
            name="stone_001",
            color=get_structure_color("stone"),
        )
        stone_glb_path = out_path / "stone_001.glb"
        stone_glb_path.write_bytes(stone_glb_bytes)
        exported_files.append(stone_glb_path)

        stone_ras = stone_mesh.copy()
        stone_ras.vertices = glb_m_to_ras_mm(stone_mesh.vertices)
        if stone_ras.is_watertight and stone_ras.volume < 0.0:
            stone_ras.invert()
        ras_meshes["stone_001"] = stone_ras
        stone_vol_mm3 = float(abs(stone_ras.volume)) if stone_ras.is_watertight else 0.0
        stone_max_d_mm = float(_max_diameter_mm(stone_ras))

        stone_centroid_ras = np.asarray(stone_ras.centroid, dtype=np.float64)
        stone_centroid_unity = ras_mm_to_unity_m(stone_centroid_ras.reshape(1, 3))[0]
        if add_generic_centerlines and precomputed_sides is not None:
            chosen_stone_target = (target_side, chosen_calyx, stone_max_d_mm)

        seg_params: dict[str, Any] = {
            "target_region": stone_info["target_region"],
            "requested_diameter_mm": 8.0,
            "seed": eff_seed,
        }
        if "stone_calyx" in stone_info:
            seg_params["stone_calyx"] = stone_info["stone_calyx"]
            seg_params["calyx_fraction"] = stone_info["calyx_fraction"]

        structures_list.append(
            {
                "id": "stone_001",
                "type": "stone",
                "side": target_side,
                "file": stone_glb_path.name,
                "provenance": SYNTHETIC_STONE_SCHEMA_PROVENANCE,
                "patient_specific": False,
                "validated": False,
                "segmentation": {
                    "method": "synthetic_calyx_insertion" if "stone_calyx" in stone_info else "synthetic_sinus_insertion",
                    "tool_version": "kits_pipeline.core.stone_insertion",
                    "parameters": seg_params,
                },
                "measurements": {
                    "volume_mm3": round(stone_vol_mm3, 3),
                    "centroid_mm": [round(float(v), 3) for v in stone_centroid_ras],
                    "centroid_unity_m": [round(float(v), 6) for v in stone_centroid_unity],
                    "bbox_min_mm": [round(float(v), 3) for v in stone_ras.bounds[0]],
                    "bbox_max_mm": [round(float(v), 3) for v in stone_ras.bounds[1]],
                    "max_diameter_mm": round(stone_max_d_mm, 3),
                    "parent_kidney": target_kidney_id,
                },
                "mesh_stats": {
                    "vertices": int(stone_info["vertices"]),
                    "faces": int(stone_info["faces"]),
                    "watertight": bool(stone_info["watertight"]),
                    "mesh_volume_mm3": round(stone_vol_mm3, 3),
                },
                "validation": None,
            }
        )
        is_synthetic = True
        limitations.insert(
            0,
            f"SYNTHETIC STONE: stone_001 is artificially inserted into {target_kidney_id} for simulation testing only "
            "and is NOT a patient finding.",
        )

    not_available_entries: list[dict[str, str]] = [
        {
            "type": "ureter",
            "reason": "Not present in segmentation labels and no ureter/lumen segmentation model is run.",
        },
        {
            "type": "renal_pelvis",
            "reason": "Not present in segmentation labels; urinary collecting system not segmented.",
        },
        {
            "type": "calyx",
            "reason": "Not present in segmentation labels; calyceal lumen not segmented.",
        },
    ]
    for excl_name, excl_type in operator_excluded:
        not_available_entries.append({"type": excl_type, "reason": f"{excl_name} excluded by operator."})
        limitations.append(f"{excl_name} ({excl_type}): excluded by operator.")

    centerlines_meta: dict[str, str] = {}
    if add_generic_centerlines:
        from core.m2_generic import centerline as m2_centerline
        from core.m2_generic import generic_collecting_system as m2_generic_cs

        for side_flag, kname in ((has_left, "kidney_left"), (has_right, "kidney_right")):
            if not side_flag:
                side_label = kname.split("_")[1]
                msg = f"{kname} is missing from segmentation; centerlines skipped for {side_label} side."
                pkg_notices.append(msg)
                not_available_entries.append({"type": f"centerlines_{side_label}", "reason": msg})

        if has_left or has_right:
            if precomputed_sides is not None:
                sides, gen_warnings = precomputed_sides, list(precomputed_warnings)
            else:
                affine_ras = _ras_affine_xyz_for_volume(labelmap_volume)
                shape_xyz = (
                    int(labelmap_volume.shape_zyx[2]),
                    int(labelmap_volume.shape_zyx[1]),
                    int(labelmap_volume.shape_zyx[0]),
                )
                k_masks_xyz: dict[str, np.ndarray] = {}
                for kname, has_side in (("kidney_right", has_right), ("kidney_left", has_left)):
                    if has_side:
                        k_masks_xyz[kname] = np.transpose(kidney_masks_zyx[kname], (2, 1, 0))
                    else:
                        # Non-degenerate local dummy solely so unmodified generate() runs the present side; discarded below.
                        dummy = np.zeros(shape_xyz, dtype=bool)
                        dx, dy, dz = (min(3, s) for s in shape_xyz)
                        dummy[:dx, :dy, :dz] = True
                        k_masks_xyz[kname] = dummy

                stones_for_gen = [
                    {
                        "id": st["id"],
                        "parent_kidney": st["measurements"].get("parent_kidney") or "kidney_left",
                        "centroid_mm": st["measurements"]["centroid_mm"],
                        "volume_mm3": st["measurements"]["volume_mm3"],
                    }
                    for st in structures_list
                    if st.get("type") == "stone"
                ]
                sides, gen_warnings = m2_generic_cs.generate(k_masks_xyz, stones_for_gen, affine_ras, shape_xyz)

            kept_warnings: list[str] = []
            for kname, has_side in (("kidney_right", has_right), ("kidney_left", has_left)):
                side_label = kname.split("_")[1]
                if not has_side:
                    sides.pop(side_label, None)

            if chosen_stone_target is not None and chosen_stone_target[0] in sides:
                tgt_side, tgt_calyx, tgt_max_d_mm = chosen_stone_target
                tgt_calyx_id = f"calyx_{tgt_calyx}_{tgt_side}"
                stone_entry = next(st for st in structures_list if st.get("id") == "stone_001")
                sc_ras = np.asarray(stone_entry["measurements"]["centroid_mm"], dtype=float)
                vol_mm3 = float(stone_entry["measurements"]["volume_mm3"])
                s_calyces = sides[tgt_side]["calyces"]
                for ci, cdict in enumerate(s_calyces):
                    if cdict["id"] != tgt_calyx_id:
                        cdict["target_stone"] = None
                        cdict["ends"] = {}
                        continue
                    ureter = sides[tgt_side]["ureter"]
                    hub_idx = int(cdict["parent"]["index"]) if cdict.get("parent") else len(ureter["points_m"]) - 1
                    hub_ras = glb_m_to_ras_mm(np.array([ureter["points_m"][hub_idx]], dtype=float))[0]
                    dvec = sc_ras - hub_ras
                    ctrl_c = [hub_ras, hub_ras + 0.35 * dvec, hub_ras + 0.70 * dvec, sc_ras]
                    pts_c = m2_centerline.resample_polyline(ctrl_c, spacing_mm=1.0)
                    r_tip = max(
                        m2_generic_cs.R_TIP,
                        (3.0 * vol_mm3 / (4.0 * np.pi)) ** (1.0 / 3.0) + 1.0,
                        0.5 * tgt_max_d_mm + 0.8,
                    )
                    arc_c = m2_centerline.arclength_mm(pts_c)
                    r_c = np.interp(arc_c / max(arc_c[-1], 1e-9), [0.0, 0.35, 1.0], [m2_generic_cs.R_HUB, m2_generic_cs.R_NECK, r_tip])
                    s_calyces[ci] = m2_centerline.make_path(
                        tgt_calyx_id,
                        "calyx",
                        tgt_side,
                        pts_c,
                        r_c,
                        "generic_supplement",
                        "placeholder_not_measured",
                        "pelvis_to_tip",
                        parent=cdict.get("parent"),
                        target_stone="stone_001",
                        ends={"tip": {"contains_stone": "stone_001"}},
                        notes="Generic placeholder branch truncated at stone_001 centre. Tip radius widened to hold the stone.",
                    )

            for w in gen_warnings:
                if (not has_right and w.startswith("kidney_right")) or (not has_left and w.startswith("kidney_left")):
                    continue
                kept_warnings.append(w)
                pkg_notices.append(w)

            cl_limitations = [GENERIC_CENTERLINES_LIMITATION, *kept_warnings]
            cl_doc = m2_centerline.build_document(
                patient_id=patient_id,
                study_id=study_id,
                sides=sides,
                is_synthetic=True,
                limitations=cl_limitations,
                produced_by="kits_pipeline.core.package_builder (m2_generic)",
            )
            cl_path = out_path / "centerlines.json"
            cl_path.write_text(json.dumps(cl_doc, indent=2), encoding="utf-8")
            exported_files.append(cl_path)
            centerlines_meta = {
                "centerlines_file": "centerlines.json",
                "centerlines_source": "generic",
            }
            extracted_ids = [str(st["id"]) for st in structures_list if st.get("type") != "stone"]
            extracted_provs = sorted({str(st["provenance"]) for st in structures_list if st.get("type") != "stone"})
            extracted_desc = ", ".join(extracted_ids)
            provenance_desc = ", ".join(extracted_provs)
            limitations = [
                f"{source_description}: research prototype testing only; not for clinical diagnosis or surgical planning.",
                f"Kidneys/pathology ({extracted_desc}) come from {provenance_desc}; structures are unvalidated against an independent clinical study (validated is false).",
                GENERIC_CENTERLINES_LIMITATION,
                *kept_warnings,
                *[f"{excl_name} ({excl_type}): excluded by operator." for excl_name, excl_type in operator_excluded],
                "No independent clinical or surgical simulation validation has been performed.",
            ]
            if is_synthetic:
                limitations.insert(
                    0,
                    "SYNTHETIC STONE: stone_001 is artificially inserted into kidney_left for simulation testing only "
                    "and is NOT a patient finding.",
                )
            not_available_entries[0]["reason"] = (
                "Not present in segmentation labels; generic placeholder template written to centerlines.json."
            )

    all_ras_pts = np.vstack([m.vertices for m in ras_meshes.values()])
    centre_ras_mm = 0.5 * (all_ras_pts.min(axis=0) + all_ras_pts.max(axis=0))
    model_centroid_m = [round(float(v), 6) for v in ras_mm_to_unity_m(centre_ras_mm.reshape(1, 3))[0]]

    vol_filename = source_volume_file or str(volume.metadata.get("filename") or "ct_volume.nii.gz")
    source_ct: dict[str, Any] = {
        "volume_file": vol_filename,
        "voxel_spacing_mm": [float(s) for s in volume.spacing],
        "shape_voxels": [int(x) for x in volume.shape_zyx],
        "contrast_phase": "unknown",
    }
    if source_dataset_case:
        source_ct["source_dataset_case"] = source_dataset_case

    metadata: dict[str, Any] = {
        "schema_version": SCHEMA_VERSION,
        "is_synthetic": is_synthetic,
        "patient_id": patient_id,
        "study_id": study_id,
        "created_utc": dt.datetime.now(dt.timezone.utc).isoformat(timespec="seconds"),
        "produced_by": "kits_pipeline.core.package_builder",
        "source_ct": source_ct,
        "coordinate_system": {
            "source": "NIfTI RAS+ mm",
            "glb_axes": "right-handed glTF: +X patient LEFT, +Y superior (up), +Z anterior (patient faces +Z)",
            "unity_axes_after_gltfast": (
                "left-handed Unity (glTFast >= 4.0, which inverts X on import): "
                "+X patient right, +Y superior (up), +Z anterior"
            ),
            "units": "metres",
            "glb_vertex_formula": (
                "glb = (-x_R, z_S, y_A) * 0.001 where RAS = (-Lx, -Py, Sz) from LPS mm ; "
                "unity = (x_R, z_S, y_A) * 0.001"
            ),
            "importer_requirement": (
                "Unity glTFast >= 4.0 (older versions invert Z instead and would rotate the model 180 deg about Y)"
            ),
            "model_centroid_m": model_centroid_m,
        },
        "structures": structures_list,
        **centerlines_meta,
        "not_available": not_available_entries,
        "limitations": limitations,
        "alignment_notices": pkg_notices,
    }
    if centerlines_meta:
        extracted_ids = [str(st["id"]) for st in structures_list if st.get("type") != "stone"]
        extracted_provs = sorted({str(st["provenance"]) for st in structures_list if st.get("type") != "stone"})
        warning_parts = [
            f"Kidneys/pathology ({', '.join(extracted_ids)}) come from {', '.join(extracted_provs)}.",
        ]
        if is_synthetic:
            warning_parts.append(
                "stone_001 is SYNTHETIC and inserted for simulation testing only (not a patient finding)."
            )
        warning_parts.append(
            "The collecting system is a GENERIC PLACEHOLDER (centerlines only, no lumen mesh, radii not measured) "
            "and is not derived from the CT."
        )
        metadata["data_warning"] = f"{source_description}: {' '.join(warning_parts)}"
    elif is_synthetic:
        metadata["data_warning"] = (
            KITS_SYNTHETIC_DATA_WARNING
            if "kits23" in source_description.lower()
            else f"{source_description}: stone_001 is SYNTHETIC and inserted for simulation testing only (not a patient finding); there is no ureter or urinary lumen."
        )

    meta_path = out_path / "metadata.json"
    meta_path.write_text(json.dumps(metadata, indent=2), encoding="utf-8")
    exported_files.append(meta_path)

    return {
        "output_dir": str(out_path),
        "files": [str(p) for p in exported_files],
        "metadata": metadata,
    }


def build_patient_model_package(
    volume: Volume | None = None,
    labelmap_volume: Volume | None = None,
    label_names: Mapping[int, str] | None = None,
    out_dir: str | Path | None = None,
    patient_id: str = "ST-K064",
    study_id: str = "STUDY-K064",
    source_description: str | None = None,
    provenance_for_labels: str | Mapping[Any, str] | None = None,
    insert_synthetic_stone: bool = False,
    add_generic_centerlines: bool = False,
    *,
    ct_path: str | Path = Path("data/sample/kits23_case_00064/imaging.nii.gz"),
    mask_path: str | Path = Path("data/sample/kits23_case_00064/segmentation.nii.gz"),
    output_dir: str | Path = Path("data/outputs/patient_model"),
    smoothing_iters: int = 10,
    decimate_ratio: float = 0.5,
    min_component_voxels: int = 5,
    stone_calyx: str = "auto",
    stone_seed: int | None = None,
    include_tumor: bool = True,
    include_cyst: bool = True,
    dataset_label: str = "KiTS23 case_00064 (public de-identified, demo only)",
) -> dict[str, Any]:
    """Create a Contract 2/3 glTF ``patient_model/`` package from aligned Volumes or CT/mask file paths.

    Call either:
      - Volume mode: ``build_patient_model_package(volume, labelmap_volume, label_names, out_dir, patient_id, study_id, source_description, provenance_for_labels, insert_synthetic_stone, add_generic_centerlines)``
      - KiTS23 path mode: ``build_patient_model_package(ct_path=..., mask_path=..., output_dir=...)``
    """
    if volume is not None or labelmap_volume is not None:
        if volume is None or labelmap_volume is None:
            raise ValueError("Both volume and labelmap_volume must be provided together.")
        target_dir = out_dir if out_dir is not None else output_dir
        desc = source_description or "Uploaded CT via SurgiTwin Console"
        return _build_package_from_volumes(
            volume=volume,
            labelmap_volume=labelmap_volume,
            label_names=label_names,
            out_dir=target_dir,
            patient_id=patient_id,
            study_id=study_id,
            source_description=desc,
            provenance_for_labels=provenance_for_labels,
            insert_synthetic_stone=insert_synthetic_stone,
            add_generic_centerlines=add_generic_centerlines,
            smoothing_iters=smoothing_iters,
            decimate_ratio=decimate_ratio,
            min_component_voxels=min_component_voxels,
            stone_calyx=stone_calyx,
            stone_seed=stone_seed,
            include_tumor=include_tumor,
            include_cyst=include_cyst,
        )

    ct_src = Path(ct_path)
    mask_src = Path(mask_path)
    target_dir = out_dir if out_dir is not None else output_dir
    ct_vol = _load_ct_volume(ct_src)
    aligned_mask, notices, label_map = load_and_align_mask(
        mask_src,
        reference_volume=ct_vol,
        label_names=label_names if label_names is not None else KITS23_LABELS,
    )
    prov = provenance_for_labels if provenance_for_labels is not None else "expert_annotation"
    desc = source_description or "KiTS23 ground-truth expert annotation"
    return _build_package_from_volumes(
        volume=ct_vol,
        labelmap_volume=aligned_mask,
        label_names=label_map,
        out_dir=target_dir,
        patient_id=patient_id,
        study_id=study_id,
        source_description=desc,
        provenance_for_labels=prov,
        insert_synthetic_stone=insert_synthetic_stone,
        add_generic_centerlines=add_generic_centerlines,
        smoothing_iters=smoothing_iters,
        decimate_ratio=decimate_ratio,
        min_component_voxels=min_component_voxels,
        stone_calyx=stone_calyx,
        stone_seed=stone_seed,
        include_tumor=include_tumor,
        include_cyst=include_cyst,
        notices=notices,
        source_volume_file=ct_src.name,
        source_dataset_case="KiTS23 case_00064 (public, de-identified, demonstration only)"
        if "kits23" in dataset_label.lower()
        else None,
    )


if __name__ == "__main__":
    result = build_patient_model_package()
    print(f"Created patient_model package in: {result['output_dir']}")
    for fpath in result["files"]:
        p = Path(fpath)
        print(f"  {p.name}: {p.stat().st_size} bytes")
    print(json.dumps(result["metadata"]["structures"], indent=2))
