# Member 2's module, copied unmodified for packaging; keep in sync with team_m2
"""Collecting-system centerlines (ureter -> renal pelvis, plus one branch per calyx).

Output frame = the frame of the GLB files, in metres (see docs/02_coordinate_convention.md):
    GLB = (-x_R, z_S, y_A) * 0.001      (+X patient LEFT, +Y superior, +Z anterior)
Internally everything is built in patient RAS+ millimetres, then converted once at the end.
"""
import datetime

import numpy as np
from scipy.interpolate import CubicSpline

from . import export

SCHEMA_VERSION = "1.0"
PROVENANCE = ["synthetic_ground_truth", "ai_generated", "manually_corrected", "threshold_derived",
              "generic_supplement", "not_visible_in_scan"]
PATIENT_SPECIFIC = {"ai_generated", "manually_corrected", "threshold_derived"}


# ---------------------------------------------------------------- geometry helpers
def resample_polyline(ctrl_mm, spacing_mm=1.0):
    """Smooth cubic curve through control points, resampled at ~uniform arc-length spacing.
    First and last output points equal the first and last control points exactly."""
    ctrl = np.asarray(ctrl_mm, dtype=float)
    keep = np.r_[True, np.linalg.norm(np.diff(ctrl, axis=0), axis=1) > 1e-6]
    ctrl = ctrl[keep]
    if len(ctrl) < 2:
        raise ValueError("need at least two distinct control points")
    t = np.r_[0.0, np.cumsum(np.linalg.norm(np.diff(ctrl, axis=0), axis=1))]
    cs = CubicSpline(t, ctrl, bc_type="natural")
    tt = np.linspace(0, t[-1], max(int(t[-1] / 0.1), 50))
    pts = cs(tt)
    s = np.r_[0.0, np.cumsum(np.linalg.norm(np.diff(pts, axis=0), axis=1))]
    n = max(int(round(s[-1] / spacing_mm)), 1) + 1
    target = np.linspace(0.0, s[-1], n)
    return np.column_stack([np.interp(target, s, pts[:, k]) for k in range(3)])


def arclength_mm(pts_mm):
    return np.r_[0.0, np.cumsum(np.linalg.norm(np.diff(pts_mm, axis=0), axis=1))]


def _segments(n, provenance, generic_ranges_mm=None, arc_mm=None):
    """Per-point provenance as index ranges. generic_ranges_mm marks arc-length ranges (from the
    first point) that were NOT visible in the CT and are generic anatomy."""
    label = np.array([provenance] * n, dtype=object)
    for a, b in (generic_ranges_mm or []):
        label[(arc_mm >= a) & (arc_mm <= b)] = "generic_supplement"
    segs, start = [], 0
    for i in range(1, n + 1):
        if i == n or label[i] != label[start]:
            segs.append(dict(from_index=int(start), to_index=int(i - 1), provenance=str(label[start])))
            start = i
    return segs


def make_path(pid, ptype, side, pts_mm, radii_mm, provenance, radius_source, direction,
              generic_ranges_mm=None, parent=None, target_stone=None, ends=None, notes=None):
    pts_mm = np.asarray(pts_mm, dtype=float)
    radii_mm = np.asarray(radii_mm, dtype=float)
    arc = arclength_mm(pts_mm)
    glb = export.ras_mm_to_glb_m(pts_mm)
    segs = _segments(len(pts_mm), provenance, generic_ranges_mm, arc)
    return dict(
        id=pid, type=ptype, side=side, direction=direction,
        patient_specific=all(s["provenance"] in PATIENT_SPECIFIC for s in segs),
        provenance_segments=segs, radius_source=radius_source,
        parent=parent, target_stone=target_stone, ends=ends or {}, notes=notes or "",
        length_m=round(float(arc[-1]) * 1e-3, 6),
        points_m=[[round(float(v), 6) for v in p] for p in glb],
        radii_m=[round(float(r) * 1e-3, 6) for r in radii_mm],
        arclength_m=[round(float(a) * 1e-3, 6) for a in arc],
    )


def build_document(patient_id, study_id, sides, is_synthetic, limitations, produced_by):
    doc = dict(
        schema_version=SCHEMA_VERSION, is_synthetic=bool(is_synthetic),
        patient_id=patient_id, study_id=study_id,
        created_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
        produced_by=produced_by,
        coordinate_system=dict(
            frame="glb_m", units="metres",
            axes="right-handed glTF frame used by the GLB files: +X patient LEFT, +Y superior (up), +Z anterior",
            glb_from_ras_mm="(-x_R, z_S, y_A) * 0.001",
            unity_from_glb=[-1, 1, 1],
            unity_note=("Unity position = GLB-frame position with X multiplied by -1 (glTFast >= 4.0 inverts X on "
                        "import), under a parent with identity transform. Apply it ONCE in the loader.")),
        sides=sides, limitations=limitations)
    if is_synthetic:
        doc["data_warning"] = "SYNTHETIC TEST DATA - generic placeholder anatomy, not a patient scan"
    return doc


# ---------------------------------------------------------------- validation
def validate_document(doc, max_step_mm=3.0):
    """Structural checks. Returns (problems, warnings). Geometry-vs-kidney checks live in the tests."""
    problems, warnings = [], []
    paths = {}
    for side, s in doc.get("sides", {}).items():
        if s.get("ureter"):
            paths[s["ureter"]["id"]] = s["ureter"]
        for c in s.get("calyces", []):
            paths[c["id"]] = c
    if not paths:
        problems.append("no paths")
    for pid, p in paths.items():
        n = len(p["points_m"])
        if not (n == len(p["radii_m"]) == len(p["arclength_m"])):
            problems.append(f"{pid}: points/radii/arclength lengths differ")
            continue
        if n < 2:
            problems.append(f"{pid}: fewer than 2 points")
            continue
        pts = np.array(p["points_m"])
        if not np.isfinite(pts).all():
            problems.append(f"{pid}: non-finite coordinates")
        if np.abs(pts).max() > 1.0:
            problems.append(f"{pid}: coordinate > 1 m: wrong units (mm?)")
        steps = np.linalg.norm(np.diff(pts, axis=0), axis=1)
        if (steps <= 0).any():
            problems.append(f"{pid}: repeated points")
        if steps.max() * 1e3 > max_step_mm:
            warnings.append(f"{pid}: largest step {steps.max()*1e3:.1f} mm exceeds {max_step_mm} mm")
        arc = np.array(p["arclength_m"])
        if abs(arc[-1] - steps.sum()) > 1e-4 or (np.diff(arc) <= 0).any():
            problems.append(f"{pid}: arclength inconsistent with points")
        r = np.array(p["radii_m"])
        if (r <= 0).any():
            problems.append(f"{pid}: non-positive radius")
        if r.min() < 2e-4 or r.max() > 2e-2:
            warnings.append(f"{pid}: radius outside 0.2-20 mm ({r.min()*1e3:.2f}-{r.max()*1e3:.2f})")
        segs = p["provenance_segments"]
        if segs[0]["from_index"] != 0 or segs[-1]["to_index"] != n - 1 or any(
                segs[i]["to_index"] + 1 != segs[i + 1]["from_index"] for i in range(len(segs) - 1)):
            problems.append(f"{pid}: provenance_segments do not cover all points contiguously")
        if any(sg["provenance"] not in PROVENANCE for sg in segs):
            problems.append(f"{pid}: unknown provenance value")
        if p["patient_specific"] != all(sg["provenance"] in PATIENT_SPECIFIC for sg in segs):
            problems.append(f"{pid}: patient_specific flag contradicts provenance_segments")
        par = p.get("parent")
        if par:
            if par["path"] not in paths:
                problems.append(f"{pid}: parent path {par['path']} missing")
            else:
                pp = np.array(paths[par["path"]]["points_m"])[par["index"]]
                if np.linalg.norm(pp - pts[0]) > 5e-4:
                    problems.append(f"{pid}: first point is not at parent index {par['index']} (>0.5 mm)")
    return problems, warnings
