"""GLB export + coordinate conversion (see docs/02_coordinate_convention.md).

Patient RAS+ mm  ->  GLB metres:  (x_R, y_A, z_S) -> (-x_R,  z_S,  y_A) * 0.001
   (glTF right-handed: +X patient LEFT, +Y superior, +Z anterior = the glTF "front faces +Z" rule)
GLB -> Unity: glTFast >= 4.0 converts handedness by INVERTING THE X AXIS (older versions inverted Z):
                                  (x_g, y_g, z_g) -> (-x_g, y_g, z_g)  =>  Unity (x_R, z_S, y_A) * 0.001
The GLB mapping is a pure rotation (det = +1), so triangle winding is NOT flipped in the file.
glTFast handles the handedness change (and winding) on import.
Source: Unity glTFast upgrade guide, "Upgrade to 4.x - Coordinate system conversion change".
"""
import numpy as np
import trimesh
from scipy.spatial import ConvexHull, distance

MM = 1e-3

COLOURS = {  # RGBA 0..1
    "kidney": [0.55, 0.22, 0.20, 0.45],
    "stone": [0.93, 0.88, 0.62, 1.0],
    "ureter": [0.85, 0.65, 0.45, 1.0],
    "renal_pelvis": [0.85, 0.65, 0.45, 1.0],
    "other": [0.7, 0.7, 0.7, 1.0],
}


def ras_mm_to_glb_m(v):
    v = np.asarray(v, dtype=np.float64)
    return np.column_stack([-v[:, 0], v[:, 2], v[:, 1]]) * MM


def glb_m_to_ras_mm(v):
    v = np.asarray(v, dtype=np.float64)
    return np.column_stack([-v[:, 0], v[:, 2], v[:, 1]]) / MM


def ras_mm_to_unity_m(v):
    v = np.asarray(v, dtype=np.float64)
    return np.column_stack([v[:, 0], v[:, 2], v[:, 1]]) * MM


def write_glb(mesh_ras_mm, structure_id, structure_type, path, rgba=None):
    """Write one structure to its own GLB; mesh node and mesh are both named `structure_id`."""
    g = trimesh.Trimesh(ras_mm_to_glb_m(mesh_ras_mm.vertices), mesh_ras_mm.faces, process=False)
    rgba = list(rgba) if rgba is not None else COLOURS.get(structure_type, COLOURS["other"])
    g.visual = trimesh.visual.TextureVisuals(material=trimesh.visual.material.PBRMaterial(
        name=f"{structure_type}_mat", baseColorFactor=rgba, metallicFactor=0.0, roughnessFactor=0.55,
        alphaMode="BLEND" if rgba[3] < 1.0 else "OPAQUE", doubleSided=rgba[3] < 1.0))
    scene = trimesh.Scene()
    scene.add_geometry(g, node_name=structure_id, geom_name=structure_id)
    data = scene.export(file_type="glb", include_normals=True)
    with open(path, "wb") as f:
        f.write(data)


def max_diameter_mm(mesh):
    pts = mesh.vertices
    try:
        pts = pts[ConvexHull(pts).vertices]
    except Exception:
        pass
    return float(distance.pdist(pts).max())


def measurements(mesh, extra=None):
    com = mesh.center_mass
    out = dict(
        volume_mm3=round(float(mesh.volume), 3),
        centroid_mm=[round(float(x), 3) for x in com],
        bbox_min_mm=[round(float(x), 3) for x in mesh.bounds[0]],
        bbox_max_mm=[round(float(x), 3) for x in mesh.bounds[1]],
        max_diameter_mm=round(max_diameter_mm(mesh), 3),
        centroid_unity_m=[round(float(x), 6) for x in ras_mm_to_unity_m(com[None, :])[0]],
    )
    if extra:
        out.update(extra)
    return out


def write_combined_glb(items, path):
    """One GLB with every structure as its own named node, all in the shared patient frame, so they line up when
    opened together. items = [(mesh_ras_mm, structure_id, structure_type, rgba_or_None), ...]"""
    scene = trimesh.Scene()
    for mesh, sid, stype, rgba in items:
        g = trimesh.Trimesh(ras_mm_to_glb_m(mesh.vertices), mesh.faces, process=False)
        c = list(rgba) if rgba is not None else COLOURS.get(stype, COLOURS["other"])
        g.visual = trimesh.visual.TextureVisuals(material=trimesh.visual.material.PBRMaterial(
            name=f"{sid}_mat", baseColorFactor=c, metallicFactor=0.0, roughnessFactor=0.55,
            alphaMode="BLEND" if c[3] < 1.0 else "OPAQUE", doubleSided=c[3] < 1.0))
        scene.add_geometry(g, node_name=sid, geom_name=sid)
    with open(path, "wb") as f:
        f.write(scene.export(file_type="glb", include_normals=True))
