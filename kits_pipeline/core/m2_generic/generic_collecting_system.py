# Member 2's module, copied unmodified for packaging; keep in sync with team_m2
"""Generic PLACEHOLDER collecting system for kidneys whose real collecting system is not usable.

Everything produced here is provenance = generic_supplement, patient_specific = False.
It is a template (renal pelvis hub, ureter, 3 calyx branches + one per extra stone) fitted inside
the kidney mask. It is NOT derived from the CT lumen, and the radii are placeholder values chosen
for software testing, not measurements.
"""
import numpy as np
from scipy import ndimage

from . import centerline as cl

# placeholder radii in mm (NOT measured)
R_HUB, R_UPJ, R_URETER, R_NECK, R_TIP = 7.0, 1.6, 2.0, 2.5, 4.0
CALYX_NAMES = ["upper", "middle", "lower"]


def _unit(v):
    return v / np.linalg.norm(v)


def kidney_frame(mask, affine, side):
    idx = np.argwhere(mask)
    world = (affine @ np.c_[idx, np.ones(len(idx))].T).T[:, :3]
    c = world.mean(axis=0)
    _, _, vt = np.linalg.svd(world - c, full_matrices=False)
    a1 = vt[0] if vt[0][2] >= 0 else -vt[0]                    # long axis, pointing superior
    med = np.array([-1.0 if side == "right" else 1.0, 0.0, 0.0])  # medial: right kidney -> -x, left -> +x (RAS)
    m = _unit(med - med.dot(a1) * a1)
    rel = world - c
    pr, mr = rel @ a1, rel @ m
    return dict(c=c, a1=a1, m=m, p_lo=float(pr.min()), p_hi=float(pr.max()),
                m_lo=float(mr.min()), m_hi=float(mr.max()))


def generate(kidney_masks, stones, affine, shape, spacing_mm=1.0):
    """
    kidney_masks : {"kidney_right": bool 3D, "kidney_left": bool 3D}
    stones       : list of dict(id, parent_kidney, centroid_mm [RAS], volume_mm3)
    affine, shape: CT geometry (RAS+ mm), used for the field-of-view limit
    returns      : (sides dict for centerline.build_document, list of warnings)
    """
    warnings = []
    inv = np.linalg.inv(affine)
    zooms = np.sqrt((affine[:3, :3] ** 2).sum(axis=0))
    corners = np.array([[i, j, k, 1.0] for i in (0, shape[0] - 1) for j in (0, shape[1] - 1)
                        for k in (0, shape[2] - 1)])
    fov_min = (affine @ corners.T).T[:, :3].min(axis=0)
    fov_max = (affine @ corners.T).T[:, :3].max(axis=0)
    sides = {}

    for kname in ("kidney_right", "kidney_left"):
        side = kname.split("_")[1]
        mask = kidney_masks[kname].astype(bool)
        edt = ndimage.distance_transform_edt(mask, sampling=zooms)

        def clearance(p):
            i = np.rint((inv @ np.append(p, 1.0))[:3]).astype(int)
            if np.any(i < 0) or np.any(i >= np.array(shape)):
                return 0.0
            return float(edt[tuple(i)])

        f = kidney_frame(mask, affine, side)
        c, a1, m = f["c"], f["a1"], f["m"]

        def nudge(p, min_clear):
            for t in np.linspace(0.0, 1.0, 41):
                q = p + (c - p) * t
                if clearance(q) >= min_clear:
                    return q
            return c

        lat = -f["m_lo"]  # lateral half-extent (positive)
        hub = nudge(c + m * 0.45 * f["m_hi"], 4.0)
        tips = {
            "upper": nudge(c + a1 * 0.55 * f["p_hi"] - m * 0.5 * lat, 3.0),
            "middle": nudge(c - m * 0.65 * lat, 3.0),
            "lower": nudge(c + a1 * 0.55 * f["p_lo"] - m * 0.5 * lat, 3.0),
        }
        targets = {k: None for k in tips}

        mine = sorted([s for s in stones if s["parent_kidney"] == kname], key=lambda s: -s["volume_mm3"])
        for s in mine:
            free = [k for k in tips if targets[k] is None]
            sc = np.array(s["centroid_mm"], dtype=float)
            if free:
                k = min(free, key=lambda q: np.linalg.norm(tips[q] - sc))
            else:
                k = f"extra{len(tips) - 2}"
                tips[k] = sc
            tips[k] = sc
            targets[k] = s

        # ---- ureter: hub -> leaves kidney medially -> descends -> (reversed) distal-to-proximal
        e1 = hub + m * (0.55 * f["m_hi"] + 6.0) - a1 * 4.0
        z_floor = fov_min[2] + 3.0
        dz_max = min(e1[2] - z_floor, 150.0)
        if dz_max < 20.0:
            warnings.append(f"{kname}: kidney too close to the inferior CT edge; ureter is only {dz_max:.0f} mm long")
        dz_max = max(dz_max, 5.0)
        med_sign = m[0] / abs(m[0]) if m[0] != 0 else 1.0
        ctrl = [hub, e1]
        for dz in np.arange(25.0, dz_max, 25.0):
            ctrl.append(e1 + np.array([med_sign * 0.10 * dz + 2.0 * np.sin(dz / 18.0), 0.05 * dz, -dz]))
        ctrl.append(e1 + np.array([med_sign * 0.10 * dz_max + 2.0 * np.sin(dz_max / 18.0), 0.05 * dz_max, -dz_max]))
        ctrl = np.clip(np.array(ctrl), fov_min + 1.0, fov_max - 1.0)
        up = cl.resample_polyline(ctrl, spacing_mm)           # hub ... distal
        arc_hub = cl.arclength_mm(up)
        d = float(np.linalg.norm(e1 - hub))
        r_up = np.interp(arc_hub, [0, 0.5 * d, d, d + 10, d + 40], [R_HUB, 4.5, R_UPJ, R_URETER, R_URETER])
        upj_idx_from_hub = int(np.argmin(np.abs(arc_hub - d)))
        pts_u, r_u = up[::-1], r_up[::-1]                       # distal -> proximal
        n_u = len(pts_u)
        ureter = cl.make_path(
            f"ureter_{side}", "ureter", side, pts_u, r_u, "generic_supplement", "placeholder_not_measured",
            "distal_to_proximal",
            ends=dict(distal=dict(reaches_bladder=False,
                                  reason="generic template stops at the CT field-of-view limit"),
                      proximal=dict(joins="pelvis_hub")),
            notes="Generic placeholder path and radii. Last point is the renal pelvis hub.")
        hub_idx = n_u - 1
        upj_idx = n_u - 1 - upj_idx_from_hub

        # ---- calyx branches: hub -> tip
        calyces = []
        for k, tip in tips.items():
            dvec = tip - hub
            ctrl_c = [hub, hub + 0.35 * dvec, hub + 0.70 * dvec, tip]
            pts_c = cl.resample_polyline(ctrl_c, spacing_mm)
            tgt = targets.get(k)
            r_tip = R_TIP if tgt is None else max(R_TIP, (3 * tgt["volume_mm3"] / (4 * np.pi)) ** (1 / 3) + 0.5)
            arc_c = cl.arclength_mm(pts_c)
            r_c = np.interp(arc_c / arc_c[-1], [0.0, 0.35, 1.0], [R_HUB, R_NECK, r_tip])
            inside = np.mean([clearance(p) > 0 for p in pts_c])
            if inside < 1.0:
                warnings.append(f"{kname}/{k}: {100*(1-inside):.0f}% of the generic calyx path is outside the kidney mask")
            calyces.append(cl.make_path(
                f"calyx_{k}_{side}", "calyx", side, pts_c, r_c, "generic_supplement", "placeholder_not_measured",
                "pelvis_to_tip", parent=dict(path=f"ureter_{side}", index=hub_idx),
                target_stone=None if tgt is None else tgt["id"],
                ends=dict(tip=dict(contains_stone=None if tgt is None else tgt["id"])),
                notes="Generic placeholder branch. Tip radius widened to hold the stone." if tgt else
                      "Generic placeholder branch."))

        sides[side] = dict(
            kidney_id=kname, ureter=ureter, calyces=calyces,
            landmarks=[
                dict(name="ureteropelvic_junction", path=f"ureter_{side}", index=int(upj_idx),
                     point_m=ureter["points_m"][upj_idx]),
                dict(name="pelvis_hub", path=f"ureter_{side}", index=int(hub_idx),
                     point_m=ureter["points_m"][hub_idx])])
    return sides, warnings
