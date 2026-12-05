"""Synthetic kidney stone insertion (simulation testing only) and HU threshold candidate check."""

from __future__ import annotations

import json
import math
from pathlib import Path
from typing import Any

import numpy as np
from scipy import ndimage
from scipy.spatial import ConvexHull, cKDTree, distance
import trimesh

from core.export import export_mesh, get_structure_color
from core.io_loader import load_nifti
from core.package_builder import glb_m_to_ras_mm, ras_mm_to_unity_m
from core.segmentation import load_and_align_mask
from core.volume import Volume

SYNTHETIC_STONE_PROVENANCE = "SYNTHETIC – inserted for simulation testing, not a patient finding"
SYNTHETIC_STONE_SCHEMA_PROVENANCE = "synthetic_inserted"
ASSUMED_STONE_DENSITY_LABEL = (
    "Assumed calcium-oxalate-like high attenuation (~1000+ HU synthetic test object; not measured from CT)"
)
KITS_SYNTHETIC_DATA_WARNING = (
    "Kidneys, tumor, and cyst are expert annotations from public KiTS23 case_00064; "
    "stone_001 is SYNTHETIC and inserted for simulation testing only (not a patient finding); "
    "there is no ureter or urinary lumen."
)


def points_inside_mesh(mesh: trimesh.Trimesh, points: np.ndarray) -> np.ndarray:
    """Return boolean mask of points strictly inside a closed triangle mesh (pure NumPy ray parity)."""
    pts = np.asarray(points, dtype=np.float64)
    if pts.ndim == 1:
        pts = pts.reshape(1, 3)

    tris = np.asarray(mesh.triangles, dtype=np.float64)
    tri_xy_min = tris[:, :, :2].min(axis=1)
    tri_xy_max = tris[:, :, :2].max(axis=1)
    v0 = tris[:, 0, :]
    e1 = tris[:, 1, :] - v0
    e2 = tris[:, 2, :] - v0
    # Ray direction d = (0, 0, 1): a = -e1_x * e2_y + e1_y * e2_x
    a = -e1[:, 0] * e2[:, 1] + e1[:, 1] * e2[:, 0]

    inside = np.zeros(len(pts), dtype=bool)
    eps = 1e-12
    for idx, p in enumerate(pts):
        cand = (
            (tri_xy_min[:, 0] <= p[0])
            & (tri_xy_max[:, 0] >= p[0])
            & (tri_xy_min[:, 1] <= p[1])
            & (tri_xy_max[:, 1] >= p[1])
            & (np.abs(a) > eps)
        )
        if not np.any(cand):
            continue
        idx_c = np.where(cand)[0]
        f = 1.0 / a[idx_c]
        s = p - v0[idx_c]
        u = f * (-s[:, 0] * e2[idx_c, 1] + s[:, 1] * e2[idx_c, 0])
        ok_u = (u >= 0.0) & (u <= 1.0)
        if not np.any(ok_u):
            continue

        idx_u = idx_c[ok_u]
        s_u = s[ok_u]
        u_u = u[ok_u]
        f_u = f[ok_u]
        v = f_u * (s_u[:, 0] * e1[idx_u, 1] - s_u[:, 1] * e1[idx_u, 0])
        ok_uv = (v >= 0.0) & (u_u + v <= 1.0)
        if not np.any(ok_uv):
            continue

        idx_uv = idx_u[ok_uv]
        s_uv = s_u[ok_uv]
        f_uv = f_u[ok_uv]
        q = np.cross(s_uv, e1[idx_uv])
        t = f_uv * np.einsum("ij,ij->i", e2[idx_uv], q)
        hits = int(np.count_nonzero(t > eps))
        inside[idx] = (hits % 2) == 1

    return inside


def find_renal_sinus_interior_point(
    kidney_mesh: trimesh.Trimesh,
    required_clearance: float,
    medial_low_x: bool = True,
) -> tuple[np.ndarray, float]:
    """Find an interior point inside ``kidney_mesh`` near the medial renal sinus region."""
    bmin, bmax = kidney_mesh.bounds
    xs = np.linspace(bmin[0], bmax[0], 18)
    ys = np.linspace(bmin[1], bmax[1], 24)
    zs = np.linspace(bmin[2], bmax[2], 18)
    grid = np.stack(np.meshgrid(xs, ys, zs, indexing="ij"), axis=-1).reshape(-1, 3)

    in_mask = points_inside_mesh(kidney_mesh, grid)
    in_pts = grid[in_mask]
    if len(in_pts) == 0:
        raise ValueError("Could not locate any interior points inside kidney mesh.")

    tree = cKDTree(np.asarray(kidney_mesh.vertices, dtype=np.float64))
    dists, _ = tree.query(in_pts)

    deep_mask = dists >= required_clearance
    candidates = in_pts[deep_mask] if np.any(deep_mask) else in_pts[np.argmax(dists) : np.argmax(dists) + 1]
    cand_dists = dists[deep_mask] if np.any(deep_mask) else dists[np.argmax(dists) : np.argmax(dists) + 1]

    cent = np.asarray(kidney_mesh.centroid, dtype=np.float64)
    # Medial side of left kidney in LPS/glTF (+X = left) is toward lower X (closer to midline)
    x_term = (candidates[:, 0] - bmin[0]) if medial_low_x else (bmax[0] - candidates[:, 0])
    score = x_term + 0.5 * np.abs(candidates[:, 1] - cent[1]) + 0.3 * np.abs(candidates[:, 2] - cent[2])
    best_idx = int(np.argmin(score))
    return candidates[best_idx], float(cand_dists[best_idx])


def create_irregular_stone_mesh(
    center: np.ndarray,
    diameter_units: float,
    seed: int = 42,
    subdivisions: int = 3,
) -> trimesh.Trimesh:
    """Create a watertight irregular noise-perturbed sphere blob centered at ``center``."""
    base = trimesh.creation.icosphere(subdivisions=subdivisions, radius=1.0)
    verts = np.asarray(base.vertices, dtype=np.float64)
    rng = np.random.default_rng(seed)
    phase = rng.uniform(0.0, 2.0 * math.pi, size=4)

    x, y, z = verts[:, 0], verts[:, 1], verts[:, 2]
    radial_scale = (
        1.0
        + 0.14 * np.sin(2.0 * x + phase[0]) * np.cos(2.0 * y + phase[1])
        + 0.10 * np.sin(3.0 * z + phase[2]) * np.cos(2.0 * x + phase[3])
        + 0.06 * np.cos(4.0 * y + 3.0 * z)
    )
    perturbed = verts * radial_scale[:, None]

    # Scale so mean bounding-box diameter equals ``diameter_units``
    raw_extents = perturbed.max(axis=0) - perturbed.min(axis=0)
    mean_raw_diam = float(np.mean(raw_extents))
    scale_factor = float(diameter_units) / mean_raw_diam
    scaled = perturbed * scale_factor + np.asarray(center, dtype=np.float64)

    stone = trimesh.Trimesh(vertices=scaled, faces=base.faces.copy(), process=True)
    if stone.is_watertight and stone.volume < 0.0:
        stone.invert()
    return stone


def generate_synthetic_stone_inside_mesh(
    kidney_mesh: trimesh.Trimesh,
    diameter_units: float,
    unit_scale_to_mm: float = 1000.0,
    seed: int = 42,
    medial_low_x: bool = True,
) -> tuple[trimesh.Trimesh, dict[str, Any]]:
    """Place ONE synthetic irregular stone inside ``kidney_mesh`` near the renal sinus."""
    half_diag_margin = float(diameter_units) * 0.65
    target_pt, clearance = find_renal_sinus_interior_point(
        kidney_mesh,
        required_clearance=half_diag_margin,
        medial_low_x=medial_low_x,
    )

    # Fit stone strictly inside kidney_mesh (shrinking slightly only if needed)
    current_diam = float(diameter_units)
    stone_mesh = create_irregular_stone_mesh(target_pt, diameter_units=current_diam, seed=seed)
    for _ in range(5):
        if np.all(points_inside_mesh(kidney_mesh, stone_mesh.vertices)):
            break
        current_diam *= 0.90
        stone_mesh = create_irregular_stone_mesh(target_pt, diameter_units=current_diam, seed=seed)

    all_inside = bool(np.all(points_inside_mesh(kidney_mesh, stone_mesh.vertices)))
    if not all_inside:
        raise RuntimeError("Failed to place synthetic stone strictly inside kidney_mesh.")

    bbox = stone_mesh.bounds[1] - stone_mesh.bounds[0]
    bbox_mm = bbox * unit_scale_to_mm
    vol_native = float(abs(stone_mesh.volume)) if stone_mesh.is_watertight else 0.0
    vol_mm3 = vol_native * (unit_scale_to_mm ** 3)
    equiv_diam_mm = float((6.0 * vol_mm3 / math.pi) ** (1.0 / 3.0)) if vol_mm3 > 0 else float(np.mean(bbox_mm))

    info = {
        "synthetic": True,
        "provenance": SYNTHETIC_STONE_PROVENANCE,
        "target_region": "kidney_left renal sinus (interior)",
        "diameter_mm": round(float(np.mean(bbox_mm)), 3),
        "equivalent_spherical_diameter_mm": round(equiv_diam_mm, 3),
        "volume_ml": round(vol_mm3 / 1000.0, 4),
        "volume_mm3": round(vol_mm3, 3),
        "assumed_density_label": ASSUMED_STONE_DENSITY_LABEL,
        "watertight": bool(stone_mesh.is_watertight),
        "vertices": int(len(stone_mesh.vertices)),
        "faces": int(len(stone_mesh.faces)),
        "clearance_to_kidney_surface_mm": round(clearance * unit_scale_to_mm, 3),
        "all_vertices_inside_kidney_left": all_inside,
    }
    return stone_mesh, info


def _max_diameter_mm(mesh: trimesh.Trimesh) -> float:
    pts = np.asarray(mesh.vertices, dtype=np.float64)
    if len(pts) < 2:
        return 0.0
    try:
        pts = pts[ConvexHull(pts).vertices]
    except Exception:
        pass
    return float(distance.pdist(pts).max())


def insert_synthetic_stone_into_package(
    package_dir: str | Path = Path("data/outputs/patient_model"),
    diameter_mm: float = 8.0,
    seed: int = 42,
) -> dict[str, Any]:
    """Insert ``stone_001.glb`` into an existing glTF ``patient_model/`` package and update metadata.json."""
    pkg_path = Path(package_dir)
    kleft_path = pkg_path / "kidney_left.glb"
    meta_path = pkg_path / "metadata.json"
    if not kleft_path.is_file() or not meta_path.is_file():
        raise FileNotFoundError(
            f"patient_model package incomplete in {pkg_path}: requires kidney_left.glb and metadata.json."
        )

    loaded = trimesh.load(kleft_path)
    kleft_mesh = (
        loaded.geometry["kidney_left"]
        if isinstance(loaded, trimesh.Scene) and "kidney_left" in loaded.geometry
        else (next(iter(loaded.geometry.values())) if isinstance(loaded, trimesh.Scene) else loaded)
    )

    stone_mesh, stone_info = generate_synthetic_stone_inside_mesh(
        kleft_mesh,
        diameter_units=float(diameter_mm) / 1000.0,
        unit_scale_to_mm=1000.0,
        seed=seed,
        medial_low_x=True,
    )

    glb_bytes = export_mesh(
        stone_mesh,
        "glb",
        name="stone_001",
        color=get_structure_color("stone"),
    )
    stone_glb_path = pkg_path / "stone_001.glb"
    stone_glb_path.write_bytes(glb_bytes)

    # Compute RAS+ mm measurements by inverting glb = (-x_R, z_S, y_A) * 0.001
    stone_ras = stone_mesh.copy()
    stone_ras.vertices = glb_m_to_ras_mm(stone_mesh.vertices)
    if stone_ras.is_watertight and stone_ras.volume < 0.0:
        stone_ras.invert()

    vol_mm3 = float(abs(stone_ras.volume)) if stone_ras.is_watertight else 0.0
    stone_entry: dict[str, Any] = {
        "id": "stone_001",
        "type": "stone",
        "side": "left",
        "file": stone_glb_path.name,
        "provenance": SYNTHETIC_STONE_SCHEMA_PROVENANCE,
        "patient_specific": False,
        "validated": False,
        "segmentation": {
            "method": "synthetic_sinus_insertion",
            "tool_version": "kits_pipeline.core.stone_insertion",
            "parameters": {
                "target_region": stone_info["target_region"],
                "requested_diameter_mm": float(diameter_mm),
                "seed": int(seed),
            },
        },
        "measurements": {
            "volume_mm3": round(vol_mm3, 3),
            "centroid_mm": [round(float(v), 3) for v in stone_ras.centroid],
            "bbox_min_mm": [round(float(v), 3) for v in stone_ras.bounds[0]],
            "bbox_max_mm": [round(float(v), 3) for v in stone_ras.bounds[1]],
            "max_diameter_mm": round(_max_diameter_mm(stone_ras), 3),
            "parent_kidney": "kidney_left",
        },
        "mesh_stats": {
            "vertices": int(stone_info["vertices"]),
            "faces": int(stone_info["faces"]),
            "watertight": bool(stone_info["watertight"]),
            "mesh_volume_mm3": round(vol_mm3, 3),
        },
        "validation": None,
    }

    meta = json.loads(meta_path.read_text(encoding="utf-8"))
    meta.setdefault("patient_id", "ST-K064")
    meta.setdefault("study_id", "STUDY-K064")
    structures = meta.get("structures")
    if isinstance(structures, list):
        filtered = [s for s in structures if s.get("id") != "stone_001"]
        filtered.append(stone_entry)
        meta["structures"] = filtered
    else:
        meta["structures"] = [stone_entry]

    meta["is_synthetic"] = True
    meta["data_warning"] = KITS_SYNTHETIC_DATA_WARNING

    limitations = list(meta.get("limitations") or [])
    synth_limitation = (
        "SYNTHETIC STONE: stone_001 is artificially inserted into kidney_left for simulation testing only "
        "and is NOT a patient finding (KiTS23 has no kidney stones)."
    )
    if synth_limitation not in limitations:
        limitations.insert(0, synth_limitation)
    meta["limitations"] = limitations

    # Refresh coordinate_system.model_centroid_m from all structures' RAS+ mm bounds
    if isinstance(meta.get("coordinate_system"), dict):
        all_mins = [s["measurements"]["bbox_min_mm"] for s in meta["structures"] if "measurements" in s]
        all_maxs = [s["measurements"]["bbox_max_mm"] for s in meta["structures"] if "measurements" in s]
        if all_mins and all_maxs:
            bmin_ras = np.min(np.asarray(all_mins, dtype=np.float64), axis=0)
            bmax_ras = np.max(np.asarray(all_maxs, dtype=np.float64), axis=0)
            centre_ras = 0.5 * (bmin_ras + bmax_ras)
            meta["coordinate_system"]["model_centroid_m"] = [
                round(float(v), 6) for v in ras_mm_to_unity_m(centre_ras.reshape(1, 3))[0]
            ]

    meta_path.write_text(json.dumps(meta, indent=2), encoding="utf-8")

    return {
        "stone_glb": str(stone_glb_path),
        "metadata_json": str(meta_path),
        "stone_metadata": stone_entry,
        "stone_diagnostics": stone_info,
    }


def find_stone_candidates_hu(
    ct_volume: Volume,
    mask_volume: Volume,
    hu_threshold: float = 300.0,
    kidney_label_ids: tuple[int, ...] = (1,),
) -> dict[str, Any]:
    """Search for voxels >= ``hu_threshold`` inside kidney mask labels (threshold check ONLY).

    This is strictly an intensity threshold check within the kidney mask and is NOT a
    validated kidney stone detector (contrast-enhanced parenchyma or calcifications can
    exceed 300 HU).
    """
    if ct_volume.shape_zyx != mask_volume.shape_zyx:
        raise ValueError(
            f"CT shape {ct_volume.shape_zyx} and mask shape {mask_volume.shape_zyx} must match."
        )

    int_mask = np.rint(mask_volume.array).astype(np.int32)
    kidney_mask = np.isin(int_mask, list(kidney_label_ids))
    if not np.any(kidney_mask):
        return {
            "hu_threshold": float(hu_threshold),
            "kidney_voxels": 0,
            "candidate_voxels": 0,
            "num_components": 0,
            "component_voxel_counts": [],
            "kidney_hu_max": None,
            "note": "Kidney mask is empty; no HU threshold check performed.",
        }

    kidney_hu = ct_volume.array[kidney_mask]
    cand_mask = kidney_mask & (ct_volume.array >= float(hu_threshold))
    labeled, n_comp = ndimage.label(cand_mask, structure=np.ones((3, 3, 3), dtype=int))
    comp_counts = np.bincount(labeled.ravel())[1:].tolist() if n_comp > 0 else []

    return {
        "hu_threshold": float(hu_threshold),
        "kidney_voxels": int(np.count_nonzero(kidney_mask)),
        "kidney_hu_min": round(float(np.min(kidney_hu)), 2),
        "kidney_hu_max": round(float(np.max(kidney_hu)), 2),
        "kidney_hu_p99": round(float(np.percentile(kidney_hu, 99)), 2),
        "candidate_voxels": int(np.count_nonzero(cand_mask)),
        "num_components": int(n_comp),
        "component_voxel_counts": [int(c) for c in comp_counts],
        "note": (
            f"Threshold-only check (HU >= {hu_threshold:.0f} within kidney mask) — "
            "NOT validated stone detection."
        ),
    }


if __name__ == "__main__":
    pkg_result = insert_synthetic_stone_into_package()
    print("=== Inserted Synthetic Stone ===")
    print(json.dumps(pkg_result["stone_metadata"], indent=2))

    ct = load_nifti("data/sample/kits23_case_00064/imaging.nii.gz")
    mask_vol, _, _ = load_and_align_mask("data/sample/kits23_case_00064/segmentation.nii.gz", ct)
    cand_result = find_stone_candidates_hu(ct, mask_vol, hu_threshold=300.0, kidney_label_ids=(1,))
    print("\n=== Threshold Stone-Candidate Search (Real Sample) ===")
    print(json.dumps(cand_result, indent=2))
