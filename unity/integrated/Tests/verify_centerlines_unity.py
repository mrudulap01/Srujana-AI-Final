"""Headless check of Contract 4 centerlines -> Unity (-x, y, z) mapping against GLB meshes.

Checks for model_packages/m2_synthetic and model_packages/kits23_real_nav_v2:
  (a) Unity sign flip (-x, y, z) hub X coordinates (raw & relative to model_centroid_m)
  (b) Calyx points + proximal hub within 1 mm of kidney GLB bounding box expanded by 10 mm
      (and records ureter distal extension toward the bladder outside the kidney bbox)
  (c) Minimum lumen radius and scope radial clearance (scope diameter = 2.80 mm)
"""

from __future__ import annotations

import json
from pathlib import Path
import sys

import numpy as np
import trimesh

SCOPE_DIAMETER_MM = 2.80
SCOPE_RADIUS_MM = SCOPE_DIAMETER_MM * 0.5
REPO_ROOT = Path(__file__).resolve().parents[3]


def to_unity(pts: list[list[float]]) -> np.ndarray:
    arr = np.asarray(pts, dtype=np.float64)
    return np.column_stack((-arr[:, 0], arr[:, 1], arr[:, 2]))


def max_outside_box_mm(pts: np.ndarray, box_min: np.ndarray, box_max: np.ndarray) -> float:
    low = np.maximum(box_min - pts, 0.0)
    high = np.maximum(pts - box_max, 0.0)
    excess = np.maximum(low, high)
    return float(np.linalg.norm(excess, axis=1).max() * 1000.0)


def check_package(pkg_name: str) -> None:
    pkg_dir = REPO_ROOT / "model_packages" / pkg_name
    meta = json.loads((pkg_dir / "metadata.json").read_text(encoding="utf-8"))
    cl = json.loads((pkg_dir / "centerlines.json").read_text(encoding="utf-8"))
    centroid = np.asarray(meta["coordinate_system"]["model_centroid_m"], dtype=np.float64)

    print(f"=== {pkg_name} ===")
    print(f"  model_centroid_m = {[round(float(v), 6) for v in centroid]}")

    hubs: dict[str, np.ndarray] = {}
    for side in ("right", "left"):
        sd = cl["sides"][side]
        kidney_id = sd["kidney_id"]
        mesh = trimesh.load(pkg_dir / f"{kidney_id}.glb", force="mesh")
        verts_u = to_unity(mesh.vertices)
        kmin = verts_u.min(axis=0)
        kmax = verts_u.max(axis=0)
        exp_min = kmin - 0.010
        exp_max = kmax + 0.010

        hub_raw = next(l["point_m"] for l in sd["landmarks"] if l["name"] == "pelvis_hub")
        hub_u = to_unity([hub_raw])[0]
        hub_centered = hub_u - centroid
        hubs[side] = hub_u

        # Verify hub is inside expanded kidney GLB bbox
        hub_excess_mm = max_outside_box_mm(hub_u.reshape(1, 3), exp_min, exp_max)
        assert hub_excess_mm <= 1.0, f"{pkg_name}/{side} hub excess {hub_excess_mm:.3f} mm > 1 mm"

        u_pts = to_unity(sd["ureter"]["points_m"])
        u_rad = np.asarray(sd["ureter"]["radii_m"], dtype=np.float64)
        u_excess_mm = max_outside_box_mm(u_pts, exp_min, exp_max)
        # Ureter UPJ/proximal half must reach kidney bbox; only distal ureter descends toward bladder
        assert max_outside_box_mm(u_pts[-1:], exp_min, exp_max) <= 1.0

        all_radii = [u_rad]
        calyx_max_excess_mm = 0.0
        for c in sd["calyces"]:
            c_pts = to_unity(c["points_m"])
            c_rad = np.asarray(c["radii_m"], dtype=np.float64)
            all_radii.append(c_rad)
            c_excess_mm = max_outside_box_mm(c_pts, exp_min, exp_max)
            calyx_max_excess_mm = max(calyx_max_excess_mm, c_excess_mm)
            assert c_excess_mm <= 1.0, f"{pkg_name}/{side}/{c['id']} calyx excess {c_excess_mm:.3f} mm > 1 mm"

        min_r_mm = float(np.concatenate(all_radii).min() * 1000.0)
        clearance_mm = min_r_mm - SCOPE_RADIUS_MM
        assert min_r_mm > SCOPE_RADIUS_MM, f"{pkg_name}/{side} min_r {min_r_mm:.2f} mm <= scope_r {SCOPE_RADIUS_MM:.2f} mm"

        print(
            f"  {side}: hub_unity={[round(float(v), 6) for v in hub_u]} | "
            f"hub_centered_x={hub_centered[0]:+.6f} m | "
            f"calyx_max_outside_(bbox+10mm)={calyx_max_excess_mm:.4f} mm | "
            f"ureter_distal_extent={u_excess_mm:.1f} mm | "
            f"min_radius={min_r_mm:.2f} mm | scope_diameter={SCOPE_DIAMETER_MM:.2f} mm | "
            f"radial_clearance={clearance_mm:.2f} mm"
        )

    assert hubs["right"][0] > hubs["left"][0], f"{pkg_name}: right hub x must be > left hub x"
    assert (hubs["right"][0] - centroid[0]) > 0.0, f"{pkg_name}: centered right hub must be +X"
    assert (hubs["left"][0] - centroid[0]) < 0.0, f"{pkg_name}: centered left hub must be -X"
    if abs(centroid[0]) < 0.02:
        assert hubs["right"][0] > 0.0 and hubs["left"][0] < 0.0


def main() -> int:
    for name in ("m2_synthetic", "kits23_real_nav_v2"):
        check_package(name)
    print("ALL CHECKS PASSED")
    return 0


if __name__ == "__main__":
    sys.exit(main())
