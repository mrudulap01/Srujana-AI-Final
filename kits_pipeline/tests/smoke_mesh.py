"""Real-data smoke test for meshing and export on KiTS23 case_00064."""

from __future__ import annotations

import json
from pathlib import Path
import sys
import warnings

import numpy as np
import trimesh

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from core.export import export_mesh, export_metadata_json, export_scene
from core.io_loader import load_nifti
from core.meshing import KITS23_LABELS, mesh_from_ct_threshold, meshes_from_labelmap


def main() -> None:
    ct_path = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz"
    mask_path = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz"
    out_dir = PROJECT_ROOT / "data" / "outputs"
    out_dir.mkdir(parents=True, exist_ok=True)

    vol = load_nifti(ct_path)
    with warnings.catch_warnings():
        warnings.simplefilter("ignore", UserWarning)
        mask_vol = load_nifti(mask_path)

    meshes, stats = meshes_from_labelmap(
        mask_vol,
        label_names=KITS23_LABELS,
        smoothing_iters=10,
        decimate_ratio=0.5,
        min_component_voxels=5,
        keep_all_components=True,
    )

    # Compare against raw voxel volume per label
    voxel_vol_mm3 = float(np.prod(mask_vol.spacing))
    int_mask = np.rint(mask_vol.array).astype(np.int32)
    print("=== Extracted Structure Stats (KiTS23 case_00064) ===")
    for name, st in stats.items():
        lbl_id = st["label_id"]
        raw_ml = float(np.count_nonzero(int_mask == lbl_id) * voxel_vol_mm3 / 1000.0)
        print(
            f"  {name:8s} | verts={st['vertices']:6d} | faces={st['faces']:6d} | "
            f"vol_ml={st['volume_ml']:7.3f} (voxel={raw_ml:7.3f}) | "
            f"watertight={st['is_watertight']} | bbox_mm={st['bbox_size_mm']} | comps={st['num_components']}"
        )

    # Per-kidney component sanity check (100-250 mL per kidney expected)
    kidney_mesh = meshes["kidney"]
    kidney_parts = kidney_mesh.split(only_watertight=False)
    print(f"\nKidney connected mesh shells: {len(kidney_parts)}")
    for idx, part in enumerate(kidney_parts, start=1):
        part_ml = abs(part.volume) / 1000.0 if part.is_watertight else 0.0
        part_bbox = [round(float(x), 2) for x in (part.bounds[1] - part.bounds[0])]
        print(f"  Kidney shell #{idx}: vol_ml={part_ml:.2f}, watertight={part.is_watertight}, bbox_mm={part_bbox}")

    # CT-only bone threshold isosurface (no mask)
    bone_mesh, bone_stats = mesh_from_ct_threshold(vol, hu_threshold=300.0, step=2)
    print(
        f"\nCT Bone (>=300 HU, step=2): verts={bone_stats['vertices']}, faces={bone_stats['faces']}, "
        f"watertight={bone_stats['is_watertight']}, bbox_mm={bone_stats['bbox_size_mm']}"
    )

    # Export files into data/outputs/
    exported_files: list[Path] = []
    for name, mesh in meshes.items():
        stl_path = out_dir / f"case_00064_{name}.stl"
        stl_path.write_bytes(export_mesh(mesh, "stl", name=name))
        exported_files.append(stl_path)

    glb_path = out_dir / "case_00064_scene.glb"
    glb_path.write_bytes(export_scene(meshes, "glb"))
    exported_files.append(glb_path)

    obj_path = out_dir / "case_00064_scene.obj"
    obj_path.write_bytes(export_scene(meshes, "obj"))
    exported_files.append(obj_path)

    zip_path = out_dir / "case_00064_stls.zip"
    zip_path.write_bytes(export_scene(meshes, "stl"))
    exported_files.append(zip_path)

    bone_stl_path = out_dir / "case_00064_bone_300hu.stl"
    bone_stl_path.write_bytes(export_mesh(bone_mesh, "stl", name="bone"))
    exported_files.append(bone_stl_path)

    meta_path = out_dir / "case_00064_metadata.json"
    meta_path.write_text(export_metadata_json(vol, stats, label_map=KITS23_LABELS), encoding="utf-8")
    exported_files.append(meta_path)

    print("\n=== Exported Files ===")
    for p in exported_files:
        print(f"  {p.name}: {p.stat().st_size} bytes")

    print("\n=== Reload Verification with trimesh ===")
    for name in meshes:
        reloaded = trimesh.load(out_dir / f"case_00064_{name}.stl")
        bbox = [round(float(x), 2) for x in (reloaded.bounds[1] - reloaded.bounds[0])]
        print(f"  Reloaded STL '{name}': verts={len(reloaded.vertices)}, bbox_mm={bbox}")

    reloaded_scene = trimesh.load(glb_path)
    print(f"  Reloaded GLB nodes: {list(reloaded_scene.geometry.keys())}")
    for gname, geom in reloaded_scene.geometry.items():
        bbox = [round(float(x), 2) for x in (geom.bounds[1] - geom.bounds[0])]
        print(f"    GLB node '{gname}': verts={len(geom.vertices)}, bbox_mm={bbox}")

    # Validate JSON parses cleanly
    parsed_meta = json.loads(meta_path.read_text(encoding="utf-8"))
    print("  Metadata JSON keys:", list(parsed_meta.keys()))


if __name__ == "__main__":
    main()
