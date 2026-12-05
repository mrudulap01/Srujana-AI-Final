"""Mask -> surface mesh (VTK Marching Cubes via PyVista) -> optimised mesh (Trimesh).

All meshes are in patient RAS+ world millimetres (same space as the CT affine).
"""
import numpy as np
import pyvista as pv
import trimesh
from scipy import ndimage


def mask_to_mesh(mask, affine, target_mm=1.0, sigma_mm=0.8, pad=3, match_volume=True):
    """Binary mask -> triangle mesh in world mm.

    The mask crop is resampled to ~target_mm voxels (so tiny stones are not blocky), lightly
    Gaussian-smoothed, then contoured with VTK Marching Cubes. Smoothing + a fixed 0.5 level
    shrinks small objects (a 4 mm stone lost >50% volume), so with match_volume=True the contour
    level is bisected until the mesh volume equals the mask volume. Physical position and scale
    are preserved through the affine. Assumes an axis-aligned RAS+ affine (checked upstream).
    """
    mask = mask.astype(bool)
    if not mask.any():
        raise ValueError("empty mask")
    zooms = np.sqrt((affine[:3, :3] ** 2).sum(axis=0))

    idx = np.argwhere(mask)
    lo = np.maximum(idx.min(axis=0) - pad, 0)
    hi = np.minimum(idx.max(axis=0) + pad + 1, mask.shape)
    crop = mask[lo[0]:hi[0], lo[1]:hi[1], lo[2]:hi[2]].astype(np.float32)

    n = np.array(crop.shape)
    out_shape = np.maximum(np.round(n * zooms / target_mm).astype(int), 4)
    z_eff = out_shape / n
    eff_spacing = zooms / z_eff
    up = ndimage.zoom(crop, z_eff, order=1, grid_mode=True, mode="nearest")
    up = ndimage.gaussian_filter(up, sigma=sigma_mm / eff_spacing)

    # centre of output voxel 0 relative to centre of input voxel `lo`, in input-voxel units
    offset_vox = (0.5 * eff_spacing - 0.5 * zooms) / zooms
    origin = (affine @ np.append(lo + offset_vox, 1.0))[:3]

    grid = pv.ImageData(dimensions=tuple(int(s) for s in up.shape),
                        spacing=tuple(float(s) for s in eff_spacing),
                        origin=tuple(float(o) for o in origin))
    grid.point_data["m"] = up.flatten(order="F")
    def contour(level):
        s = grid.contour([level], scalars="m", method="marching_cubes").triangulate().clean()
        if s.n_points == 0:
            return s, 0.0
        f = s.faces.reshape(-1, 4)[:, 1:]
        return s, abs(float(trimesh.Trimesh(np.asarray(s.points), f, process=False).volume))

    level = 0.5
    if match_volume:
        target_vol = float(mask.sum() * np.prod(zooms))
        lo_l, hi_l = 0.05, 0.95  # volume decreases as level increases
        for _ in range(14):
            level = 0.5 * (lo_l + hi_l)
            _, v = contour(level)
            if v > target_vol:
                lo_l = level
            else:
                hi_l = level
    surf, _ = contour(level)
    if surf.n_points == 0:
        raise ValueError("marching cubes produced no surface")
    faces = surf.faces.reshape(-1, 4)[:, 1:]
    m = trimesh.Trimesh(np.asarray(surf.points, dtype=np.float64), faces, process=False)
    m.metadata["contour_level"] = round(float(level), 4)
    return m


def optimise_mesh(mesh, taubin_iters=10, max_faces=20000, preserve_volume=True):
    """Clean, smooth (volume-preserving Taubin), decimate, repair and validate a mesh."""
    m = mesh.copy()
    m.merge_vertices()
    m.update_faces(m.nondegenerate_faces())
    m.remove_unreferenced_vertices()

    # keep the largest connected component (drops floating specks)
    parts = m.split(only_watertight=False)
    if len(parts) > 1:
        m = max(parts, key=lambda p: len(p.faces))

    n_before = len(m.faces)
    v0 = abs(float(m.volume))
    trimesh.smoothing.filter_taubin(m, lamb=0.5, nu=-0.53, iterations=taubin_iters)
    if len(m.faces) > max_faces:
        m = m.simplify_quadric_decimation(face_count=max_faces)
    trimesh.repair.fill_holes(m)
    trimesh.repair.fix_normals(m)
    m.remove_unreferenced_vertices()
    if preserve_volume and v0 > 0 and m.volume > 0:
        # Smoothing/decimation shrink small meshes; restore the pre-smoothing volume with a
        # uniform scale about the centroid (shrinkage on a 4 mm stone was ~15%).
        s = (v0 / float(m.volume)) ** (1.0 / 3.0)
        c = m.center_mass
        m.vertices = (m.vertices - c) * s + c
        m.metadata["volume_scale_correction"] = round(float(s), 5)
    m.metadata["faces_before_decimation"] = n_before
    return m


def mesh_report(m):
    return dict(vertices=int(len(m.vertices)), faces=int(len(m.faces)),
                watertight=bool(m.is_watertight), winding_consistent=bool(m.is_winding_consistent),
                mesh_volume_mm3=round(float(m.volume), 3))
