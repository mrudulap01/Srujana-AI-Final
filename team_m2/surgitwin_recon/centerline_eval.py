"""Compare recovered centerlines with a reference centerlines document (same JSON format)."""
import numpy as np

from . import export


def _pts(p):
    return export.glb_m_to_ras_mm(np.array(p["points_m"]))


def _dense(pts, step=0.5):
    out = [pts[0]]
    for a, b in zip(pts[:-1], pts[1:]):
        n = max(int(np.linalg.norm(b - a) / step), 1)
        out.extend(a + (b - a) * (i / n) for i in range(1, n + 1))
    return np.array(out)


def polyline_distance(a, b):
    """Symmetric mean and max distance (mm) between two polylines."""
    da, db = _dense(a), _dense(b)
    d_ab = np.array([np.linalg.norm(db - q, axis=1).min() for q in da])
    d_ba = np.array([np.linalg.norm(da - q, axis=1).min() for q in db])
    both = np.concatenate([d_ab, d_ba])
    return float(both.mean()), float(both.max())


def compare(rec, ref):
    """Per side: hub error, ureter distance/length/radius error, calyx matching by tip proximity."""
    out = {}
    for side, rs in rec["sides"].items():
        gs = ref["sides"][side]
        ru, gu = _pts(rs["ureter"]), _pts(gs["ureter"])
        m, mx = polyline_distance(ru, gu)
        e = dict(hub_error_mm=round(float(np.linalg.norm(ru[-1] - gu[-1])), 2),
                 ureter_mean_dist_mm=round(m, 2), ureter_max_dist_mm=round(mx, 2),
                 ureter_length_error_mm=round(float(rs["ureter"]["length_m"] - gs["ureter"]["length_m"]) * 1e3, 1),
                 n_calyces_rec=len(rs["calyces"]), n_calyces_ref=len(gs["calyces"]), calyces=[])
        rr = np.array(rs["ureter"]["radii_m"]) * 1e3
        gr = np.array(gs["ureter"]["radii_m"]) * 1e3
        e["ureter_mean_radius_error_mm"] = round(abs(float(rr[: len(rr) // 2].mean() - gr[: len(gr) // 2].mean())), 2)
        left = list(gs["calyces"])
        for c in rs["calyces"]:
            cp = _pts(c)
            if not left:
                break
            g = min(left, key=lambda q: np.linalg.norm(_pts(q)[-1] - cp[-1]))
            left.remove(g)
            gp = _pts(g)
            cm, cmx = polyline_distance(cp, gp)
            e["calyces"].append(dict(rec=c["id"], ref=g["id"], tip_error_mm=round(float(np.linalg.norm(cp[-1] - gp[-1])), 2),
                                     mean_dist_mm=round(cm, 2), max_dist_mm=round(cmx, 2)))
        e["unmatched_reference_calyces"] = [g["id"] for g in left]
        out[side] = e
    return out
