"""Synthetic kidney stone insertion (simulation testing only) and HU threshold candidate check."""

from __future__ import annotations

import json
import math
from pathlib import Path
from typing import Any
import zlib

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
    if len(pts) == 0:
        return np.zeros(0, dtype=bool)

    tris = np.asarray(mesh.triangles, dtype=np.float64)
    tri_xy_min = tris[:, :, :2].min(axis=1)
    tri_xy_max = tris[:, :, :2].max(axis=1)
    # Pre-filter triangles whose XY bounding box overlaps the query points' overall XY bounding box.
    pts_xy_min = pts[:, :2].min(axis=0)
    pts_xy_max = pts[:, :2].max(axis=0)
    tri_keep = (
        (tri_xy_max[:, 0] >= pts_xy_min[0])
        & (tri_xy_min[:, 0] <= pts_xy_max[0])
        & (tri_xy_max[:, 1] >= pts_xy_min[1])
        & (tri_xy_min[:, 1] <= pts_xy_max[1])
    )
    if not np.any(tri_keep):
        return np.zeros(len(pts), dtype=bool)
    tris = tris[tri_keep]
    tri_xy_min = tri_xy_min[tri_keep]
    tri_xy_max = tri_xy_max[tri_keep]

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


VALID_CALYX_CHOICES = ("upper", "middle", "lower")


def resolve_stone_calyx_and_seed(
    study_id: str,
    stone_calyx: str = "auto",
    stone_seed: int | None = None,
) -> tuple[str, int]:
    """Deterministically resolve ('upper'|'middle'|'lower', integer seed) from study_id and options."""
    choice = (stone_calyx or "auto").strip().lower()
    sid = (study_id or "").strip()
    if choice == "auto":
        idx = int(zlib.crc32(sid.encode("utf-8")) % len(VALID_CALYX_CHOICES))
        chosen = VALID_CALYX_CHOICES[idx]
    elif choice in VALID_CALYX_CHOICES:
        chosen = choice
    else:
        raise ValueError(f"Unsupported stone_calyx '{stone_calyx}'. Expected 'auto', 'upper', 'middle', or 'lower'.")

    if stone_seed is None:
        eff_seed = int(zlib.crc32(f"{sid}:{chosen}".encode("utf-8")) & 0x7FFFFFFF)
    else:
        eff_seed = int(stone_seed)
    return chosen, eff_seed


def _kidney_surface_tree(kidney_mesh: trimesh.Trimesh) -> cKDTree:
    n_samples = min(5000, max(2000, int(len(kidney_mesh.faces))))
    surf_pts, _ = trimesh.sample.sample_surface(kidney_mesh, n_samples)
    combined = np.vstack([np.asarray(surf_pts, dtype=np.float64), np.asarray(kidney_mesh.vertices, dtype=np.float64)])
    return cKDTree(combined)


def generate_synthetic_stone_along_calyx(
    kidney_mesh: trimesh.Trimesh,
    calyx_points_glb_m: np.ndarray,
    diameter_units: float = 0.008,
    unit_scale_to_mm: float = 1000.0,
    seed: int = 42,
    kidney_id: str = "kidney_left",
    calyx_name: str = "middle",
) -> tuple[trimesh.Trimesh, dict[str, Any]]:
    """Place ONE synthetic stone at a seeded fraction [0.70, 1.00] along a calyx path inside kidney_mesh.

    Enforces surface clearance >= stone_radius + 1 mm (0.001 m) and full vertex containment.
    """
    pts = np.asarray(calyx_points_glb_m, dtype=np.float64)
    if pts.ndim != 2 or pts.shape[0] < 2 or pts.shape[1] != 3:
        raise ValueError("calyx_points_glb_m must be an (N>=2, 3) array.")

    seg_lens = np.linalg.norm(np.diff(pts, axis=0), axis=1)
    arc = np.r_[0.0, np.cumsum(seg_lens)]
    total_len = max(float(arc[-1]), 1e-9)
    arc_norm = arc / total_len

    rng = np.random.default_rng(int(seed) & 0x7FFFFFFF)
    target_frac = float(rng.uniform(0.70, 1.00))

    def eval_at_frac(f: float) -> np.ndarray:
        f_clamped = float(np.clip(f, 0.0, 1.0))
        return np.array([float(np.interp(f_clamped, arc_norm, pts[:, k])) for k in range(3)], dtype=np.float64)

    p_nominal = eval_at_frac(target_frac)
    surf_tree = _kidney_surface_tree(kidney_mesh)

    # Candidate points sorted by proximity to target_frac along [0.70, 1.00]
    fracs = [target_frac]
    for delta in np.linspace(0.02, 0.30, 15):
        for candidate_f in (target_frac - delta, target_frac + delta):
            if 0.70 <= candidate_f <= 1.00:
                fracs.append(float(candidate_f))

    # Build ordered candidates: directly on curve first, then small local interior nudges around curve points
    local_offsets = [np.zeros(3, dtype=np.float64)]
    for r_step in (0.002, 0.004, 0.006, 0.008):
        for dx in (-1.0, 0.0, 1.0):
            for dy in (-1.0, 0.0, 1.0):
                for dz in (-1.0, 0.0, 1.0):
                    if dx == 0.0 and dy == 0.0 and dz == 0.0:
                        continue
                    vec = np.array([dx, dy, dz], dtype=np.float64)
                    vec = vec / np.linalg.norm(vec) * r_step
                    local_offsets.append(vec)

    cand_points: list[tuple[float, np.ndarray]] = []
    for f in fracs[:7]:
        base = eval_at_frac(f)
        cand_points.append((f, base))
    for off in local_offsets[1:]:
        cand_points.append((target_frac, p_nominal + off))
    for f in fracs[1:6]:
        base = eval_at_frac(f)
        for off in local_offsets[1:27]:
            cand_points.append((f, base + off))
    # Fallback deeper along the calyx shaft if outer tip is very thin
    for f in np.linspace(0.68, 0.35, 8):
        base = eval_at_frac(float(f))
        cand_points.append((float(f), base))
        for off in local_offsets[1:27]:
            cand_points.append((float(f), base + off))

    cand_coords = np.array([c[1] for c in cand_points], dtype=np.float64)
    in_flags = points_inside_mesh(kidney_mesh, cand_coords)
    min_diam = 0.003  # 3 mm minimum fallback if kidney cortex is exceptionally thin
    current_diam = float(diameter_units)
    margin_units = 1.0 / float(unit_scale_to_mm)  # 1 mm in native mesh units (0.001 m)

    chosen_mesh: trimesh.Trimesh | None = None
    chosen_frac = target_frac
    chosen_clearance = 0.0

    # Try nominal diameter first, shrinking slightly only if local cortex thickness cannot accommodate full margin
    for scale_pass in (1.0, 0.85, 0.72, 0.60, 0.48):
        try_diam = max(min_diam, current_diam * scale_pass)
        try_rad = 0.5 * try_diam
        req_clearance = try_rad + margin_units

        # Check all inside candidates in order (direct curve points come first)
        best_backup: tuple[float, float, np.ndarray] | None = None
        for idx, (cf, cpt) in enumerate(cand_points):
            if not in_flags[idx]:
                continue
            clr = float(surf_tree.query(cpt)[0])
            if clr >= req_clearance:
                test_mesh = create_irregular_stone_mesh(cpt, diameter_units=try_diam, seed=seed)
                if np.all(points_inside_mesh(kidney_mesh, test_mesh.vertices)):
                    chosen_mesh = test_mesh
                    chosen_frac = cf
                    chosen_clearance = clr
                    break
            elif best_backup is None or clr > best_backup[0]:
                best_backup = (clr, cf, cpt)

        if chosen_mesh is not None:
            break

        # If on last scale pass nothing hit req_clearance along calyx, try renal sinus fallback
        if scale_pass == 0.48:
            try:
                sinus_pt, sinus_clr = find_renal_sinus_interior_point(
                    kidney_mesh,
                    required_clearance=req_clearance,
                    medial_low_x=(kidney_id == "kidney_left"),
                )
                test_mesh = create_irregular_stone_mesh(sinus_pt, diameter_units=try_diam, seed=seed)
                if np.all(points_inside_mesh(kidney_mesh, test_mesh.vertices)):
                    chosen_mesh = test_mesh
                    chosen_frac = target_frac
                    chosen_clearance = float(surf_tree.query(sinus_pt)[0])
                    break
            except Exception:
                pass
            if best_backup is not None:
                clr, cf, cpt = best_backup
                fit_diam = max(0.0025, 2.0 * max(0.0005, clr - margin_units))
                test_mesh = create_irregular_stone_mesh(cpt, diameter_units=fit_diam, seed=seed)
                if np.all(points_inside_mesh(kidney_mesh, test_mesh.vertices)):
                    chosen_mesh = test_mesh
                    chosen_frac = cf
                    chosen_clearance = clr
                    break

    if chosen_mesh is None:
        return generate_synthetic_stone_inside_mesh(
            kidney_mesh,
            diameter_units=diameter_units,
            unit_scale_to_mm=unit_scale_to_mm,
            seed=seed,
            medial_low_x=(kidney_id == "kidney_left"),
        )

    bbox = chosen_mesh.bounds[1] - chosen_mesh.bounds[0]
    bbox_mm = bbox * unit_scale_to_mm
    vol_native = float(abs(chosen_mesh.volume)) if chosen_mesh.is_watertight else 0.0
    vol_mm3 = vol_native * (unit_scale_to_mm ** 3)
    equiv_diam_mm = float((6.0 * vol_mm3 / math.pi) ** (1.0 / 3.0)) if vol_mm3 > 0 else float(np.mean(bbox_mm))

    info = {
        "synthetic": True,
        "provenance": SYNTHETIC_STONE_PROVENANCE,
        "target_region": f"{kidney_id} {calyx_name} calyx",
        "stone_calyx": calyx_name,
        "stone_seed": int(seed),
        "calyx_fraction": round(float(chosen_frac), 4),
        "diameter_mm": round(float(np.mean(bbox_mm)), 3),
        "equivalent_spherical_diameter_mm": round(equiv_diam_mm, 3),
        "volume_ml": round(vol_mm3 / 1000.0, 4),
        "volume_mm3": round(vol_mm3, 3),
        "assumed_density_label": ASSUMED_STONE_DENSITY_LABEL,
        "watertight": bool(chosen_mesh.is_watertight),
        "vertices": int(len(chosen_mesh.vertices)),
        "faces": int(len(chosen_mesh.faces)),
        "clearance_to_kidney_surface_mm": round(chosen_clearance * unit_scale_to_mm, 3),
        "all_vertices_inside_kidney": True,
    }
    return chosen_mesh, info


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
