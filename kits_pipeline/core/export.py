"""STL, OBJ, and GLB mesh export along with physical metadata JSON serialization."""

from __future__ import annotations

import io
import json
from typing import Any, Mapping
import zipfile

import numpy as np
import trimesh

from core.meshing import COORDINATE_CONVENTION
from core.volume import Volume

STRUCTURE_COLORS_RGBA: dict[str, tuple[int, int, int, int]] = {
    "kidney": (59, 130, 246, 255),        # blue
    "kidney_left": (59, 130, 246, 255),   # blue
    "kidney_right": (96, 165, 250, 255),  # blue
    "tumor": (239, 68, 68, 255),          # red
    "cyst": (34, 197, 94, 255),           # green
    "kidney_cyst_left": (34, 197, 94, 255),
    "kidney_cyst_right": (74, 222, 128, 255),
    "stone": (250, 204, 21, 255),         # yellow
    "bone": (226, 232, 240, 255),
    "skin": (251, 191, 156, 160),
}

_FALLBACK_PALETTE: list[tuple[int, int, int, int]] = [
    (34, 211, 238, 255),
    (168, 85, 247, 255),
    (249, 115, 22, 255),
    (236, 72, 153, 255),
    (20, 184, 166, 255),
    (163, 230, 53, 255),
]


def get_structure_color(name: str, index: int = 0) -> tuple[int, int, int, int]:
    """Return a deterministic RGBA uint8 color tuple for an anatomical structure name."""
    key = name.strip().lower()
    if key in STRUCTURE_COLORS_RGBA:
        return STRUCTURE_COLORS_RGBA[key]
    return _FALLBACK_PALETTE[index % len(_FALLBACK_PALETTE)]


def _colorize_mesh(mesh: trimesh.Trimesh, rgba: tuple[int, int, int, int]) -> trimesh.Trimesh:
    """Return a copy of ``mesh`` with uniform RGBA visual color for GLB export."""
    colored = mesh.copy()
    color_arr = np.tile(np.asarray(rgba, dtype=np.uint8), (len(colored.vertices), 1))
    colored.visual = trimesh.visual.ColorVisuals(mesh=colored, vertex_colors=color_arr)
    return colored


def _to_bytes(exported: bytes | str) -> bytes:
    """Normalize trimesh export output (bytes or str) to UTF-8 bytes."""
    if isinstance(exported, bytes):
        return exported
    return exported.encode("utf-8")


def export_mesh(
    mesh: trimesh.Trimesh,
    fmt: str,
    name: str = "structure",
    color: tuple[int, int, int, int] | None = None,
) -> bytes:
    """Export a single Trimesh to ``stl``, ``obj``, or ``glb`` bytes."""
    norm_fmt = fmt.strip().lower().lstrip(".")
    if norm_fmt not in ("stl", "obj", "glb"):
        raise ValueError(f"Unsupported mesh export format '{fmt}'. Expected stl, obj, or glb.")

    if norm_fmt == "glb":
        rgba = color or get_structure_color(name)
        scene = trimesh.Scene()
        scene.add_geometry(_colorize_mesh(mesh, rgba), node_name=name, geom_name=name)
        return _to_bytes(scene.export(file_type="glb"))

    return _to_bytes(mesh.export(file_type=norm_fmt))


def export_scene(
    meshes_dict: Mapping[str, trimesh.Trimesh],
    fmt: str,
    colors: Mapping[str, tuple[int, int, int, int]] | None = None,
) -> bytes:
    """Export multiple named structures as a combined GLB/OBJ or a ZIP of per-structure STLs."""
    if not meshes_dict:
        raise ValueError("meshes_dict is empty; nothing to export.")

    norm_fmt = fmt.strip().lower().lstrip(".")
    if norm_fmt not in ("stl", "obj", "glb"):
        raise ValueError(f"Unsupported scene export format '{fmt}'. Expected stl, obj, or glb.")

    if norm_fmt == "stl":
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, mode="w", compression=zipfile.ZIP_DEFLATED) as zf:
            for name, mesh in meshes_dict.items():
                stl_bytes = export_mesh(mesh, "stl", name=name)
                zf.writestr(f"{name}.stl", stl_bytes)
        return buf.getvalue()

    scene = trimesh.Scene()
    for idx, (name, mesh) in enumerate(meshes_dict.items()):
        if norm_fmt == "glb":
            rgba = colors[name] if colors and name in colors else get_structure_color(name, idx)
            geom = _colorize_mesh(mesh, rgba)
        else:
            geom = mesh.copy()
        scene.add_geometry(geom, node_name=name, geom_name=name)

    return _to_bytes(scene.export(file_type=norm_fmt))


def export_metadata_json(
    volume: Volume,
    meshes_stats: Mapping[str, Mapping[str, Any]],
    label_map: Mapping[int | str, str] | None = None,
) -> str:
    """Serialize physical geometry, source metadata, label map, and mesh metrics to JSON."""
    payload = {
        "units": "mm",
        "coordinate_convention": COORDINATE_CONVENTION,
        "source_type": volume.source_type,
        "source_filename": volume.metadata.get("filename")
        or volume.metadata.get("SeriesInstanceUID")
        or "unknown",
        "modality": volume.modality,
        "dimensions_zyx": list(volume.shape_zyx),
        "spacing_mm": [float(s) for s in volume.spacing],
        "origin_mm": [float(o) for o in volume.origin],
        "direction": [[float(c) for c in row] for row in volume.direction],
        "orientation_code": volume.orientation_code,
        "label_map": {str(k): str(v) for k, v in (label_map or {}).items()},
        "meshes": dict(meshes_stats),
    }
    return json.dumps(payload, indent=2)
