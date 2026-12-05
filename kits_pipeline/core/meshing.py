"""Marching cubes surface extraction, mesh smoothing, and per-label 3D mesh generation."""

from __future__ import annotations

import math
from typing import Any, Mapping

import numpy as np
from scipy import ndimage
from skimage import measure
import trimesh

from core.volume import Volume

# Coordinate convention:
# All output mesh vertices are in DICOM/SimpleITK patient LPS coordinates in millimetres:
#   +X = Left, +Y = Posterior, +Z = Superior
# Mapping from voxel index (ix, iy, iz) to world LPS (mm):
#   p_lps = origin + direction @ (np.array([ix, iy, iz]) * spacing)
# (If a viewer expects RAS, negate X and Y: (-X, -Y, +Z).)
COORDINATE_CONVENTION = "LPS"

KITS23_LABELS: dict[int, str] = {
    1: "kidney",
    2: "tumor",
    3: "cyst",
}

TOTALSEGMENTATOR_LABELS: dict[int, str] = {
    1: "spleen",
    2: "kidney_right",
    3: "kidney_left",
    4: "gallbladder",
    5: "liver",
    6: "stomach",
    7: "pancreas",
    8: "adrenal_gland_right",
    9: "adrenal_gland_left",
    10: "lung_upper_lobe_left",
    11: "lung_lower_lobe_left",
    12: "lung_upper_lobe_right",
    13: "lung_middle_lobe_right",
    14: "lung_lower_lobe_right",
    15: "esophagus",
    16: "trachea",
    17: "thyroid_gland",
    18: "small_bowel",
    19: "duodenum",
    20: "colon",
    21: "urinary_bladder",
    22: "prostate",
    23: "kidney_cyst_left",
    24: "kidney_cyst_right",
    51: "heart",
    52: "aorta",
    53: "pulmonary_vein",
    54: "brachiocephalic_trunk",
    55: "subclavian_artery_right",
    56: "subclavian_artery_left",
    57: "common_carotid_artery_right",
    58: "common_carotid_artery_left",
    59: "brachiocephalic_vein_left",
    60: "brachiocephalic_vein_right",
    61: "atrial_appendage_left",
    62: "inferior_vena_cava",
    63: "portal_vein_and_splenic_vein",
    64: "iliac_artery_left",
    65: "iliac_artery_right",
    66: "iliac_vena_left",
    67: "iliac_vena_right",
}


def _filter_connected_components(
    mask_bool: np.ndarray,
    min_component_voxels: int,
    keep_all_components: bool,
) -> tuple[np.ndarray, int]:
    """Keep components meeting ``min_component_voxels`` (all or largest only)."""
    if min_component_voxels <= 1 and keep_all_components:
        labeled, num_features = ndimage.label(mask_bool, structure=np.ones((3, 3, 3), dtype=int))
        return mask_bool, int(num_features)

    labeled, num_features = ndimage.label(mask_bool, structure=np.ones((3, 3, 3), dtype=int))
    if num_features == 0:
        return np.zeros_like(mask_bool, dtype=bool), 0

    counts = np.bincount(labeled.ravel())
    counts[0] = 0  # exclude background

    if keep_all_components:
        keep_ids = np.where(counts >= max(1, min_component_voxels))[0]
    else:
        best_id = int(np.argmax(counts))
        keep_ids = (
            np.array([best_id], dtype=int)
            if counts[best_id] >= max(1, min_component_voxels)
            else np.array([], dtype=int)
        )

    if len(keep_ids) == 0:
        return np.zeros_like(mask_bool, dtype=bool), 0

    filtered = np.isin(labeled, keep_ids)
    return filtered, int(len(keep_ids))


def _compute_mesh_stats(mesh: trimesh.Trimesh, num_components: int) -> dict[str, Any]:
    """Compute geometric metrics in physical millimetres and millilitres."""
    watertight = bool(mesh.is_watertight)
    vol_mm3 = float(abs(mesh.volume)) if watertight else 0.0
    bounds = mesh.bounds
    bbox_size = (bounds[1] - bounds[0]).tolist()
    return {
        "vertices": int(len(mesh.vertices)),
        "faces": int(len(mesh.faces)),
        "surface_area_mm2": round(float(mesh.area), 2),
        "volume_mm3": round(vol_mm3, 2),
        "volume_ml": round(vol_mm3 / 1000.0, 3),
        "is_watertight": watertight,
        "bounds_min_mm": [round(float(v), 2) for v in bounds[0]],
        "bounds_max_mm": [round(float(v), 2) for v in bounds[1]],
        "bbox_size_mm": [round(float(v), 2) for v in bbox_size],
        "num_components": int(num_components),
        "coordinate_convention": COORDINATE_CONVENTION,
    }


def _apply_decimation(mesh: trimesh.Trimesh, decimate_ratio: float) -> trimesh.Trimesh:
    """Apply quadric decimation while guarding tiny meshes against collapse."""
    if decimate_ratio <= 0.0:
        return mesh
    if decimate_ratio >= 1.0:
        raise ValueError(f"decimate_ratio must be in [0.0, 1.0), got {decimate_ratio}.")

    n_faces = len(mesh.faces)
    # Keep small structures (e.g., cysts or stones) from collapsing below 40 faces
    if n_faces <= 80:
        return mesh
    max_removable_ratio = 1.0 - (40.0 / float(n_faces))
    effective_ratio = min(float(decimate_ratio), max_removable_ratio)
    if effective_ratio <= 0.01:
        return mesh

    decimated = mesh.simplify_quadric_decimation(percent=effective_ratio)
    if len(decimated.faces) == 0 or len(decimated.vertices) == 0:
        return mesh
    return decimated


def mesh_from_mask(
    mask_bool: np.ndarray,
    spacing: tuple[float, float, float],
    origin: tuple[float, float, float],
    direction: np.ndarray,
    smoothing_iters: int = 10,
    decimate_ratio: float = 0.5,
    min_component_voxels: int = 5,
    keep_all_components: bool = True,
) -> tuple[trimesh.Trimesh, dict[str, Any]]:
    """Extract a metric LPS-space Trimesh surface from a 3D boolean mask.

    Args:
        mask_bool: 3D boolean array in ``(z, y, x)`` index order.
        spacing: Voxel spacing ``(sx, sy, sz)`` in millimetres.
        origin: LPS physical origin ``(ox, oy, oz)`` in millimetres.
        direction: 3x3 direction cosines matrix (columns = image X, Y, Z axes in LPS).
        smoothing_iters: Taubin volume-preserving smoothing cycles (rounded up to even passes).
        decimate_ratio: Fraction of faces to remove via quadric decimation in ``[0.0, 1.0)``.
        min_component_voxels: Minimum connected-component voxel count to retain (safe default
            preserves small lesions/stones while rejecting 1-4 voxel specks).
        keep_all_components: If True (default), keep all components >= ``min_component_voxels``
            (needed for bilateral kidneys, multiple cysts, or multiple stones). If False, keep
            only the single largest component.
    """
    mask = np.asarray(mask_bool, dtype=bool)
    if mask.ndim != 3:
        raise ValueError(f"mask_bool must be 3D (z, y, x), got shape {mask.shape}.")
    if not np.any(mask):
        raise ValueError("Cannot extract mesh from an empty mask.")

    sx, sy, sz = (float(spacing[0]), float(spacing[1]), float(spacing[2]))
    ox, oy, oz = (float(origin[0]), float(origin[1]), float(origin[2]))
    dir_mat = np.asarray(direction, dtype=np.float64).reshape(3, 3)

    # Crop tightly around foreground with 2-voxel margin for speed
    coords = np.argwhere(mask)
    z0, y0, x0 = np.maximum(coords.min(axis=0) - 2, 0)
    z1, y1, x1 = np.minimum(coords.max(axis=0) + 3, mask.shape)
    cropped = mask[z0:z1, y0:y1, x0:x1]

    filtered, num_components = _filter_connected_components(
        cropped,
        min_component_voxels=min_component_voxels,
        keep_all_components=keep_all_components,
    )
    if not np.any(filtered):
        raise ValueError(
            f"All mask components were smaller than min_component_voxels={min_component_voxels}."
        )

    # Pad with 1 False voxel on all faces so boundary-touching structures stay watertight
    padded = np.pad(filtered.astype(np.float32), pad_width=1, mode="constant", constant_values=0.0)
    verts_zyx_mm, faces, _, _ = measure.marching_cubes(
        padded,
        level=0.5,
        spacing=(sz, sy, sx),
    )

    # Convert cropped+padded (z, y, x) mm coordinates back to full-volume image (x, y, z) mm
    vx_mm = verts_zyx_mm[:, 2] + float(x0 - 1) * sx
    vy_mm = verts_zyx_mm[:, 1] + float(y0 - 1) * sy
    vz_mm = verts_zyx_mm[:, 0] + float(z0 - 1) * sz
    pts_local_mm = np.column_stack((vx_mm, vy_mm, vz_mm))

    # Transform to patient LPS world coordinates (mm)
    verts_lps = np.array([ox, oy, oz], dtype=np.float64) + pts_local_mm @ dir_mat.T

    # Account for (z,y,x) -> (x,y,z) axis swap (det=-1) and direction orientation so faces
    # keep outward winding and are never inverted/mirrored.
    swap_mat = np.array([[0.0, 0.0, 1.0], [0.0, 1.0, 0.0], [1.0, 0.0, 0.0]], dtype=np.float64)
    if np.linalg.det(dir_mat @ swap_mat) < 0.0:
        faces = faces[:, [0, 2, 1]]

    mesh = trimesh.Trimesh(vertices=verts_lps, faces=faces, process=True)
    if mesh.is_watertight and mesh.volume < 0.0:
        mesh.invert()

    if smoothing_iters > 0 and len(mesh.faces) > 0:
        # Even number of passes alternates shrinkage and dilation to preserve volume
        passes = int(smoothing_iters) + (int(smoothing_iters) % 2)
        trimesh.smoothing.filter_taubin(mesh, lamb=0.5, nu=0.52, iterations=passes)

    mesh = _apply_decimation(mesh, decimate_ratio)
    if mesh.is_watertight and mesh.volume < 0.0:
        mesh.invert()

    stats = _compute_mesh_stats(mesh, num_components=num_components)
    return mesh, stats


def meshes_from_labelmap(
    labelmap: Volume | np.ndarray,
    label_names: Mapping[int, str] | None = None,
    spacing: tuple[float, float, float] | None = None,
    origin: tuple[float, float, float] | None = None,
    direction: np.ndarray | None = None,
    smoothing_iters: int = 10,
    decimate_ratio: float = 0.5,
    min_component_voxels: int = 5,
    keep_all_components: bool = True,
) -> tuple[dict[str, trimesh.Trimesh], dict[str, dict[str, Any]]]:
    """Generate one metric mesh per non-zero label actually present in ``labelmap``."""
    if isinstance(labelmap, Volume):
        arr = labelmap.array
        sp = labelmap.spacing
        org = labelmap.origin
        dir_mat = labelmap.direction
    else:
        arr = np.asarray(labelmap)
        if spacing is None or origin is None or direction is None:
            raise ValueError("spacing, origin, and direction are required when labelmap is an ndarray.")
        sp = spacing
        org = origin
        dir_mat = direction

    name_map = dict(label_names) if label_names is not None else {}
    int_arr = np.rint(arr).astype(np.int32, copy=False)
    present_labels = [int(lbl) for lbl in np.unique(int_arr) if int(lbl) > 0]

    meshes: dict[str, trimesh.Trimesh] = {}
    stats: dict[str, dict[str, Any]] = {}
    for lbl in present_labels:
        mask = int_arr == lbl
        if not np.any(mask):
            continue
        struct_name = name_map.get(lbl, f"label_{lbl}")
        try:
            mesh, st = mesh_from_mask(
                mask_bool=mask,
                spacing=sp,
                origin=org,
                direction=dir_mat,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
                min_component_voxels=min_component_voxels,
                keep_all_components=keep_all_components,
            )
            st["label_id"] = lbl
            meshes[struct_name] = mesh
            stats[struct_name] = st
        except ValueError:
            # Skip labels whose components are all below min_component_voxels
            continue

    return meshes, stats


def mesh_from_ct_threshold(
    volume: Volume,
    hu_threshold: float,
    step: int = 2,
    smoothing_iters: int = 6,
    decimate_ratio: float = 0.5,
    min_component_voxels: int = 25,
) -> tuple[trimesh.Trimesh, dict[str, Any]]:
    """Generate a CT-only isosurface (e.g., bone >= 300 HU, skin >= -300 HU) without a mask.

    Downsamples ``volume`` by ``step`` along each axis for interactive speed and adjusts
    voxel spacing accordingly so the exported surface remains in exact millimetres.
    """
    if step < 1:
        raise ValueError(f"step must be >= 1, got {step}.")

    sub = volume.array[::step, ::step, ::step]
    mask = sub >= float(hu_threshold)
    if not np.any(mask):
        raise ValueError(f"No voxels found at or above {hu_threshold} HU.")

    sx, sy, sz = volume.spacing
    stepped_spacing = (sx * step, sy * step, sz * step)
    mesh, stats = mesh_from_mask(
        mask_bool=mask,
        spacing=stepped_spacing,
        origin=volume.origin,
        direction=volume.direction,
        smoothing_iters=smoothing_iters,
        decimate_ratio=decimate_ratio,
        min_component_voxels=min_component_voxels,
        keep_all_components=True,
    )
    stats["hu_threshold"] = float(hu_threshold)
    stats["downsample_step"] = int(step)
    return mesh, stats
