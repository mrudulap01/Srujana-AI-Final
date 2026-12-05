"""Build centerlines.json from curves drawn in 3D Slicer (Markups > Curve, saved as .mrk.json).

Coordinates: Slicer's .mrk.json declares its coordinate system. Default is LPS (x and y negated
relative to RAS). We convert to patient RAS+ mm = NIfTI world mm. This is only correct if the curve
and volume carry NO transform in Slicer (harden or remove transforms before saving).

Radius: Slicer curves have no radius. Supply a lumen segmentation (NIfTI, same geometry as the CT)
and the radius is the distance to the nearest non-lumen voxel (maximum inscribed sphere, the same
quantity VMTK centerlines report), or fall back to a flagged default placeholder.
"""
import json
import os

import nibabel as nib
import numpy as np
from scipy import ndimage

from . import centerline as cl


def read_slicer_curve(path):
    """-> control points as (N,3) array in patient RAS+ mm."""
    d = json.load(open(path))
    m = d["markups"][0]
    pts = np.array([cp["position"] for cp in m["controlPoints"]], dtype=float)
    cs = str(m.get("coordinateSystem", "LPS")).upper()
    if cs == "LPS":
        pts = pts * np.array([-1.0, -1.0, 1.0])
    elif cs != "RAS":
        raise ValueError(f"{path}: unsupported coordinateSystem {cs}")
    units = m.get("coordinateUnits", "mm")
    if str(units).lower() not in ("mm", "millimeter", "millimetre"):
        raise ValueError(f"{path}: expected millimetre units, got {units}")
    if len(pts) < 2:
        raise ValueError(f"{path}: curve has fewer than 2 control points")
    return pts


def radii_from_mask(pts_ras_mm, mask_path, min_radius_mm=0.3, smooth=5):
    """Maximum-inscribed-sphere radius (mm) at each point, from a binary lumen segmentation."""
    img = nib.load(mask_path)
    mask = np.asanyarray(img.dataobj) > 0
    zooms = np.array(img.header.get_zooms()[:3], dtype=float)
    edt = ndimage.distance_transform_edt(mask, sampling=zooms)
    inv = np.linalg.inv(img.affine)
    idx = np.rint((inv @ np.c_[pts_ras_mm, np.ones(len(pts_ras_mm))].T).T[:, :3]).astype(int)
    ok = np.all((idx >= 0) & (idx < np.array(mask.shape)), axis=1)
    r = np.zeros(len(pts_ras_mm))
    r[ok] = edt[tuple(idx[ok].T)]
    frac_zero = float(np.mean(r <= 0))
    if smooth > 1:
        k = np.ones(smooth) / smooth
        r = np.convolve(np.pad(r, smooth // 2, mode="edge"), k, mode="valid")
    return np.maximum(r, min_radius_mm), frac_zero


def assemble(spec, base_dir=".", spacing_mm=1.0):
    """
    spec = {
      "patient_id": "...", "study_id": "...", "is_synthetic": false,
      "paths": [
        {"id": "ureter_right", "type": "ureter", "side": "right", "curve": "ureter_right.mrk.json",
         "reverse": false,                      # true if you drew proximal -> distal
         "lumen_mask": "ureter_right_lumen.nii.gz",   # optional
         "default_radius_mm": 2.0,              # used when no lumen_mask (flagged as placeholder)
         "provenance": "manually_corrected",    # for the part that IS visible in the CT
         "generic_ranges_mm": [[0, 40]],        # arc-length ranges (from first point) NOT visible = generic
         "distal_reaches_bladder": true},       # ureter only
        {"id": "calyx_upper_right", "type": "calyx", "side": "right", "curve": "calyx_upper_right.mrk.json",
         "parent": "ureter_right", "default_radius_mm": 3.0, "provenance": "manually_corrected",
         "target_stone": "stone_001"}
      ],
      "limitations": ["..."]
    }
    A calyx curve is snapped to start at the parent path's last point (the pelvis hub) when within 3 mm.
    Returns (document, warnings).
    """
    warnings, built, order = [], {}, []
    for ps in spec["paths"]:
        pts = read_slicer_curve(os.path.join(base_dir, ps["curve"]))
        if ps.get("reverse"):
            pts = pts[::-1]
        parent = None
        if ps.get("parent"):
            par = built[ps["parent"]]
            hub = np.array(par["_pts_mm"][-1])
            if np.linalg.norm(pts[0] - hub) > 3.0:
                raise ValueError(f"{ps['id']}: first point is {np.linalg.norm(pts[0]-hub):.1f} mm from the parent's "
                                 "last point (pelvis hub); redraw or check direction/reverse")
            pts = np.vstack([hub, pts[1:]])
            parent = dict(path=ps["parent"], index=len(par["_pts_mm"]) - 1)
        rs = cl.resample_polyline(pts, spacing_mm)
        if ps.get("lumen_mask"):
            r, fz = radii_from_mask(rs, os.path.join(base_dir, ps["lumen_mask"]))
            src = "lumen_mask_edt"
            if fz > 0.2:
                warnings.append(f"{ps['id']}: {100*fz:.0f}% of centerline points are outside the lumen mask")
        else:
            r = np.full(len(rs), float(ps.get("default_radius_mm", 2.0)))
            src = "default_placeholder"
            warnings.append(f"{ps['id']}: no lumen_mask, constant placeholder radius {r[0]} mm")
        arc = cl.arclength_mm(rs)
        ends = {}
        if ps["type"] == "ureter":
            ends = dict(distal=dict(reaches_bladder=bool(ps.get("distal_reaches_bladder", False))),
                        proximal=dict(joins="pelvis_hub"))
        path = cl.make_path(
            ps["id"], ps["type"], ps["side"], rs, r, ps.get("provenance", "manually_corrected"), src,
            "distal_to_proximal" if ps["type"] == "ureter" else "pelvis_to_tip",
            generic_ranges_mm=ps.get("generic_ranges_mm"), parent=parent, target_stone=ps.get("target_stone"),
            ends=ends, notes=ps.get("notes", ""))
        path["_pts_mm"] = rs.tolist()
        built[ps["id"]] = path
        order.append(ps["id"])

    sides = {}
    for ps in spec["paths"]:
        s = sides.setdefault(ps["side"], dict(kidney_id=f"kidney_{ps['side']}", ureter=None, calyces=[], landmarks=[]))
        p = built[ps["id"]]
        (s.__setitem__("ureter", p) if ps["type"] == "ureter" else s["calyces"].append(p))
    for side, s in sides.items():
        if s["ureter"] is None:
            raise ValueError(f"side {side}: no ureter path (calyx branches need the ureter/pelvis path as parent)")
        n = len(s["ureter"]["points_m"])
        s["landmarks"].append(dict(name="pelvis_hub", path=s["ureter"]["id"], index=n - 1,
                                   point_m=s["ureter"]["points_m"][-1]))
    for p in built.values():
        p.pop("_pts_mm", None)
    doc = cl.build_document(spec["patient_id"], spec["study_id"], sides, spec.get("is_synthetic", False),
                            spec.get("limitations") or ["Centerlines drawn by hand in 3D Slicer; accuracy depends on "
                                                        "CT visibility and the annotator."],
                            "surgitwin_recon.slicer_import (Member 2)")
    problems, w2 = cl.validate_document(doc)
    if problems:
        raise ValueError("assembled centerlines failed validation: " + "; ".join(problems))
    return doc, warnings + w2


def write_slicer_curve(pts_ras_mm, path, name="Curve", every_mm=5.0):
    """Write a Slicer Markups Curve (.mrk.json, LPS, mm). Control points are thinned to ~every_mm
    (Slicer interpolates a smooth curve through them). UNTESTED in Slicer itself."""
    pts = np.asarray(pts_ras_mm, dtype=float)
    s = cl.arclength_mm(pts)
    n = max(int(round(s[-1] / every_mm)), 1) + 1
    keep = sorted(set(int(np.argmin(np.abs(s - a))) for a in np.linspace(0, s[-1], n)))
    lps = pts[keep] * np.array([-1.0, -1.0, 1.0])
    cps = [dict(id=str(i + 1), label=f"{name}-{i + 1}", description="", associatedNodeID="",
                position=[float(v) for v in p], orientation=[-1, -0, -0, -0, -1, -0, 0, 0, 1],
                selected=True, locked=False, visibility=True, positionStatus="defined")
           for i, p in enumerate(lps)]
    doc = {"@schema": "https://raw.githubusercontent.com/slicer/slicer/master/Modules/Loadable/Markups/Resources/Schema/markups-schema-v1.0.0.json#",
           "markups": [dict(type="Curve", coordinateSystem="LPS", coordinateUnits="mm", locked=False,
                            fixedNumberOfControlPoints=False, labelFormat="%N-%d", controlPoints=cps,
                            measurements=[], display=dict(visibility=True))]}
    with open(path, "w") as f:
        json.dump(doc, f, indent=1)
