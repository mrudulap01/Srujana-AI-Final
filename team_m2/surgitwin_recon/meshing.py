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
    are preserved through the full affine, including a small rotation (Contract 1 v1.1 allows up to
    1 degree of obliquity). The surface is built in scaled index space (mm along the voxel axes) and then
    mapped to world space with the affine's rotation and translation.
    """
    mask = mask.astype(bool)
    if not mask.any():
        raise ValueError("empty mask")
    zooms = np.sqrt((affine[:3, :3] ** 2).sum(axis=0))
    rot = affine[:3, :3] / zooms                      # unit column vectors: rotation (and any axis flips)

    idx = np.argwhere(mask)
    lo = idx.min(axis=0) - pad                      # may be negative: a mask touching the volume edge gets zero padding
    hi = idx.max(axis=0) + pad + 1                  # outside the volume, so the surface closes instead of staying open
    crop = np.zeros(hi - lo, dtype=np.float32)
    s_lo, s_hi = np.maximum(lo, 0), np.minimum(hi, mask.shape)
    crop[tuple(slice(a - l, b - l) for a, b, l in zip(s_lo, s_hi, lo))] = \
        mask[tuple(slice(a, b) for a, b in zip(s_lo, s_hi))].astype(np.float32)

    n = np.array(crop.shape)
    out_shape = np.maximum(np.round(n * zooms / target_mm).astype(int), 4)
    z_eff = out_shape / n
    eff_spacing = zooms / z_eff
    up = ndimage.zoom(crop, z_eff, order=1, grid_mode=True, mode="nearest")
    up = ndimage.gaussian_filter(up, sigma=sigma_mm / eff_spacing)

    # centre of output voxel 0 relative to centre of input voxel `lo`, in input-voxel units
    offset_vox = (0.5 * eff_spacing - 0.5 * zooms) / zooms
    origin_local = (lo + offset_vox) * zooms          # position in scaled index space (mm along voxel axes)

    grid = pv.ImageData(dimensions=tuple(int(s) for s in up.shape),
                        spacing=tuple(float(s) for s in eff_spacing),
                        origin=tuple(float(o) for o in origin_local))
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
    pts_world = np.asarray(surf.points, dtype=np.float64) @ rot.T + affine[:3, 3]
    if np.linalg.det(rot) < 0:                       # a reflecting affine flips triangle winding
        faces = faces[:, ::-1]
    m = trimesh.Trimesh(pts_world, faces, process=False)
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
    m.metadata["boundary_edges_before_repair"] = _boundary_edges(m)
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


def _boundary_edges(m):
    """Edges used by exactly one face = the rim of a hole (0 for a closed mesh)."""
    e = np.sort(m.edges, axis=1)
    _, counts = np.unique(e, axis=0, return_counts=True)
    return int((counts == 1).sum())


def mesh_inspection(m):
    """Geometry validation report (Module 8: hole detection, geometry validation, mesh inspection)."""
    edges = m.edges_unique_length
    areas = m.area_faces
    # triangle quality: 4*sqrt(3)*A / (a^2+b^2+c^2) is 1 for equilateral, ->0 for slivers
    tri = m.vertices[m.faces]
    sq = (np.linalg.norm(tri[:, 1] - tri[:, 0], axis=1) ** 2 + np.linalg.norm(tri[:, 2] - tri[:, 1], axis=1) ** 2 +
          np.linalg.norm(tri[:, 0] - tri[:, 2], axis=1) ** 2)
    q = 4 * np.sqrt(3) * areas / np.maximum(sq, 1e-12)
    nonmanifold = int((np.unique(np.sort(m.edges, axis=1), axis=0, return_counts=True)[1] > 2).sum())
    return dict(
        watertight=bool(m.is_watertight), winding_consistent=bool(m.is_winding_consistent),
        positive_volume=bool(m.volume > 0), boundary_edges=_boundary_edges(m),
        boundary_edges_before_repair=int(m.metadata.get("boundary_edges_before_repair", -1)),
        nonmanifold_edges=nonmanifold, degenerate_faces=int((areas < 1e-9).sum()),
        euler_number=int(m.euler_number), connected_components=int(len(m.split(only_watertight=False))),
        edge_length_mm=dict(min=round(float(edges.min()), 3), mean=round(float(edges.mean()), 3), max=round(float(edges.max()), 3)),
        triangle_quality=dict(min=round(float(q.min()), 3), p5=round(float(np.percentile(q, 5)), 3), mean=round(float(q.mean()), 3)),
        surface_area_mm2=round(float(m.area), 1), volume_mm3=round(float(m.volume), 2))


def collision_mesh(m, max_faces=400):
    """Low-poly, watertight stand-in for physics (Member 4). Quadric-decimated from the optimised mesh; if that cannot be
    made watertight the convex hull is used instead (flagged). Never use the convex hull for lumen/cavity logic."""
    c = m.simplify_quadric_decimation(face_count=max_faces) if len(m.faces) > max_faces else m.copy()
    trimesh.repair.fill_holes(c); trimesh.repair.fix_normals(c)
    kind = "decimated"
    if not (c.is_watertight and c.volume > 0):
        c, kind = m.convex_hull, "convex_hull"
    return c, dict(kind=kind, faces=int(len(c.faces)), watertight=bool(c.is_watertight),
                   volume_mm3=round(float(c.volume), 2), volume_ratio_vs_mesh=round(float(c.volume / m.volume), 3))
