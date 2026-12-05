"""Module 4 baseline: collecting-system centerlines from CONTRAST-FILLED lumen (excretory-phase CT).

Method (classical, no training): HU threshold -> connected components touching the kidneys -> 1 mm isotropic
resampling -> 3D skeleton -> tree (minimum spanning tree) -> spur pruning -> hub (widest lumen inside the kidney)
-> ureter = longest branch leaving the kidney, calyces = branches ending inside the kidney -> smoothed centerline
with lumen radius (maximum inscribed sphere from the distance transform).

LIMITS (read before use):
  * It only works where contrast actually fills the lumen. On non-contrast CT the collecting system is mostly
    invisible; assess_visibility() then says so and NO anatomy is produced (record `not_visible_in_scan`).
  * HU alone cannot separate contrast from stones, bone or vascular calcification. Bone must be excluded by a
    mask (e.g. TotalSegmentator bones); stones inside the lumen merge with it.
  * The hub is the widest part of the lumen inside the kidney: wrong in hydronephrosis or a very large stone.
  * Both ureters can merge in the bladder; sides are separated geodesically from each hub.
  * Output is `threshold_derived` and has NOT been validated on real excretory CT. Review every result in 3D Slicer.
"""
import networkx as nx
import numpy as np
from scipy import ndimage
from skimage.morphology import skeletonize

from . import centerline as cl

ISO_MM = 1.0
_OFFS = [o for o in np.array(np.meshgrid([-1, 0, 1], [-1, 0, 1], [-1, 0, 1], indexing="ij")).reshape(3, -1).T.tolist()
         if o != [0, 0, 0] and tuple(o) > (0, 0, 0)]  # 13 unique neighbour directions


def _dilate_mm(mask, mm, zooms):
    it = max(int(np.ceil(mm / min(zooms))), 1)
    return ndimage.binary_dilation(mask, iterations=it)


def candidate_lumen(ct_hu, kidney_masks, spacing_mm, exclude=None, hu_min=250.0, kidney_margin_mm=6.0,
                    min_volume_mm3=200.0):
    """Bright voxels (contrast) that form components touching the kidneys. Returns (mask, info)."""
    zooms = np.asarray(spacing_mm, dtype=float)
    cand = ct_hu >= hu_min
    if exclude is not None:
        cand &= ~_dilate_mm(exclude.astype(bool), 2.0, zooms)
    union = np.zeros(ct_hu.shape, bool)
    for m in kidney_masks.values():
        union |= m.astype(bool)
    near = _dilate_mm(union, kidney_margin_mm, zooms)
    lab, n = ndimage.label(cand, structure=ndimage.generate_binary_structure(3, 3))
    keep = np.zeros(ct_hu.shape, bool)
    vox = float(np.prod(zooms))
    for i in range(1, n + 1):
        m = lab == i
        if m.sum() * vox >= min_volume_mm3 and (m & near).any():
            keep |= m
    return keep, dict(hu_min=hu_min, candidate_components=int(n), kept_volume_mm3=round(float(keep.sum() * vox), 1))


def assess_visibility(lumen, kidney_masks, spacing_mm, min_lumen_mm3=800.0, min_extent_mm=30.0):
    """Is a collecting system visible enough to extract centerlines from? Conservative on purpose."""
    zooms = np.asarray(spacing_mm, dtype=float)
    vox = float(np.prod(zooms))
    union = np.zeros(lumen.shape, bool)
    for m in kidney_masks.values():
        union |= m.astype(bool)
    near = _dilate_mm(union, 6.0, zooms)
    inside = lumen & near
    vol = float(inside.sum() * vox)
    extent = 0.0
    lab, n = ndimage.label(inside, structure=ndimage.generate_binary_structure(3, 3))
    for i in range(1, n + 1):                     # longest SINGLE component: two separate stones are not a tube
        idx = np.argwhere(lab == i) * zooms
        extent = max(extent, float(np.linalg.norm(idx.max(0) - idx.min(0))))
    visible = vol >= min_lumen_mm3 and extent >= min_extent_mm
    return dict(visible=bool(visible), lumen_volume_near_kidneys_mm3=round(vol, 1), lumen_extent_mm=round(extent, 1),
                thresholds=dict(min_lumen_mm3=min_lumen_mm3, min_extent_mm=min_extent_mm),
                reason=None if visible else ("not_visible_in_scan: too little contrast-density lumen near the kidneys "
                                             "(likely a non-contrast scan or no excretion)"))


# --------------------------------------------------------------------------- skeleton tree
def _to_iso_grid(arr, lo, hi, zooms, order):
    crop = arr[lo[0]:hi[0], lo[1]:hi[1], lo[2]:hi[2]]
    n = np.array(crop.shape)
    out = np.maximum(np.round(n * zooms / ISO_MM).astype(int), 2)
    z = out / n
    up = ndimage.zoom(crop.astype(np.float32), z, order=order, grid_mode=True, mode="grid-constant")
    return up, z


def _build_graph(skel, spacing):
    coords = np.argwhere(skel)
    lut = -np.ones(skel.shape, dtype=np.int64)
    lut[tuple(coords.T)] = np.arange(len(coords))
    g = nx.Graph()
    g.add_nodes_from(range(len(coords)))
    for o in _OFFS:
        nb = coords + np.array(o)
        ok = np.all((nb >= 0) & (nb < np.array(skel.shape)), axis=1)
        j = np.full(len(coords), -1)
        j[ok] = lut[tuple(nb[ok].T)]
        w = float(np.linalg.norm(np.array(o) * spacing))
        for a in np.nonzero(j >= 0)[0]:
            g.add_edge(int(a), int(j[a]), w=w)
    return coords, g


def _prune_spurs(tree, protected, min_len):
    changed = True
    while changed:
        changed = False
        for leaf in [n for n in tree if tree.degree(n) == 1 and n not in protected]:
            path, length, cur, prev = [leaf], 0.0, leaf, None
            while True:
                nxt = [m for m in tree[cur] if m != prev]
                if not nxt:
                    break
                prev, cur = cur, nxt[0]
                length += tree[prev][cur]["w"]
                if tree.degree(cur) >= 3 or cur in protected:
                    break
                path.append(cur)
            reached_junction = tree.degree(cur) >= 3
            if reached_junction and length < min_len:
                tree.remove_nodes_from(path)
                changed = True
    return tree


def extract_tree(lumen, kidney_masks, affine, min_branch_mm=4.0, smooth_nodes=7):
    """Centerlines per side from a lumen mask. Returns (sides dict | {}, report dict)."""
    zooms = np.sqrt((affine[:3, :3] ** 2).sum(axis=0))
    rot = affine[:3, :3] / zooms
    rep = dict(warnings=[], sides={})
    if not lumen.any():
        rep["warnings"].append("empty lumen mask")
        return {}, rep
    idx = np.argwhere(lumen)
    lo = np.maximum(idx.min(0) - 3, 0)
    hi = np.minimum(idx.max(0) + 4, lumen.shape)
    up, z = _to_iso_grid(lumen, lo, hi, zooms, order=1)
    lum = up > 0.5
    eff = zooms / z                                              # mm per iso-grid voxel along each voxel axis
    edt = ndimage.distance_transform_edt(lum, sampling=eff)
    skel = skeletonize(lum)
    if not skel.any():
        rep["warnings"].append("skeleton is empty")
        return {}, rep
    kid_up = {k: _to_iso_grid(m.astype(np.uint8), lo, hi, zooms, order=0)[0] > 0 for k, m in kidney_masks.items()}
    kid_near = {k: ndimage.binary_dilation(m, iterations=3) for k, m in kid_up.items()}

    def world(c):  # iso-grid index -> world mm
        orig = lo + (np.asarray(c, float) + 0.5) / z - 0.5
        return (np.asarray(affine) @ np.append(orig, 1.0))[:3]

    coords, g = _build_graph(skel, eff)
    # keep the components that actually touch a kidney
    comp_ok = set()
    for comp in nx.connected_components(g):
        pts = coords[list(comp)]
        if any(kid_up[k][tuple(pts.T)].any() for k in kid_up):
            comp_ok |= comp
    g = g.subgraph(comp_ok).copy()
    if g.number_of_nodes() == 0:
        rep["warnings"].append("no skeleton component touches a kidney")
        return {}, rep

    # hub per kidney = skeleton node inside the kidney with the largest inscribed radius
    hubs = {}
    for k, m in kid_up.items():
        nodes = [n for n in g if m[tuple(coords[n])]]
        if nodes:
            hubs[k] = max(nodes, key=lambda n: edt[tuple(coords[n])])
    if not hubs:
        rep["warnings"].append("no lumen inside any kidney")
        return {}, rep
    # separate sides geodesically (both ureters may join in the bladder)
    _, paths = nx.multi_source_dijkstra(g, list(hubs.values()), weight="w")
    owner = {n: p[0] for n, p in paths.items()}
    sides = {}
    for k, hub in hubs.items():
        side = k.split("_")[1]
        sub = g.subgraph([n for n, o in owner.items() if o == hub]).copy()
        tree = nx.minimum_spanning_tree(sub, weight="w")
        tree = _prune_spurs(tree, {hub}, min_branch_mm)
        leaves = [n for n in tree if tree.degree(n) == 1 and n != hub]
        dist = nx.single_source_dijkstra_path_length(tree, hub, weight="w")
        inside = [n for n in leaves if kid_near[k][tuple(coords[n])]]
        outside = [n for n in leaves if n not in inside]
        if not outside:
            rep["warnings"].append(f"{k}: no ureter leaves the kidney in the lumen mask (contrast does not reach outside)")
            rep["sides"][side] = dict(ureter_found=False, calyces=len(inside))
            continue
        end = max(outside, key=lambda n: dist[n])               # farthest branch leaving the kidney
        others = [n for n in outside if n != end]
        if others:
            rep["warnings"].append(f"{k}: {len(others)} extra branch(es) end outside the kidney and were ignored")

        def build(path_nodes):
            pts = np.array([world(coords[n]) for n in path_nodes])
            rad = np.array([edt[tuple(coords[n])] for n in path_nodes])
            from scipy.ndimage import uniform_filter1d
            sm = uniform_filter1d(pts, size=min(smooth_nodes, len(pts)), axis=0, mode="nearest")
            sm[0], sm[-1] = pts[0], pts[-1]
            arc = cl.arclength_mm(sm)
            ctrl_i = sorted(set([0, len(sm) - 1] + [int(np.argmin(np.abs(arc - a))) for a in np.arange(0, arc[-1], 3.0)]))
            ctrl = sm[ctrl_i]
            res = cl.resample_polyline(ctrl, 1.0)
            ra = np.interp(cl.arclength_mm(res) / max(cl.arclength_mm(res)[-1], 1e-9), arc / max(arc[-1], 1e-9),
                           uniform_filter1d(rad, size=min(5, len(rad)), mode="nearest"))
            return res, np.clip(ra, 0.3, 20.0)

        hub_world = world(coords[hub])
        up_pts, up_rad = build(nx.shortest_path(tree, hub, end, weight="w"))
        up_pts, up_rad = up_pts[::-1], up_rad[::-1]            # distal -> proximal, last point = hub
        up_pts[-1] = hub_world
        ureter = cl.make_path(
            f"ureter_{side}", "ureter", side, up_pts, up_rad, "threshold_derived", "lumen_mask_edt",
            "distal_to_proximal",
            ends=dict(distal=dict(reaches_bladder=False, reason="visible contrast ends here (or at the field of view)"),
                      proximal=dict(joins="pelvis_hub")),
            notes="Threshold-derived from contrast-filled lumen; widest-lumen heuristic for the hub.")
        hub_idx = len(up_pts) - 1
        ordered = sorted(inside, key=lambda n: -world(coords[n])[2])       # superior -> inferior
        names = ["upper", "middle", "lower"] if len(ordered) == 3 else [f"{i + 1:02d}" for i in range(len(ordered))]
        calyces = []
        for nm, n in zip(names, ordered):
            pts, rad = build(nx.shortest_path(tree, hub, n, weight="w"))
            pts[0] = hub_world
            calyces.append(cl.make_path(
                f"calyx_{nm}_{side}", "calyx", side, pts, rad, "threshold_derived", "lumen_mask_edt", "pelvis_to_tip",
                parent=dict(path=f"ureter_{side}", index=hub_idx), ends=dict(tip={}),
                notes="Threshold-derived from contrast-filled lumen; branch shares its start with other branches."))
        sides[side] = dict(kidney_id=k, ureter=ureter, calyces=calyces,
                           landmarks=[dict(name="pelvis_hub", path=f"ureter_{side}", index=hub_idx,
                                           point_m=ureter["points_m"][hub_idx])])
        rep["sides"][side] = dict(ureter_found=True, calyces=len(calyces), ureter_length_mm=round(ureter["length_m"] * 1e3, 1),
                                  hub_mm=[round(float(v), 1) for v in hub_world], hub_radius_mm=round(float(up_rad[-1]), 2))
    return sides, rep


def segment_urinary(ct_hu, kidney_masks, affine, exclude=None, hu_min=250.0):
    """Full baseline: lumen -> visibility check -> centerlines. Returns (sides, report).
    If the system is not visible, sides is {} and report['visibility']['visible'] is False."""
    zooms = np.sqrt((affine[:3, :3] ** 2).sum(axis=0))
    lumen, info = candidate_lumen(ct_hu, kidney_masks, zooms, exclude, hu_min)
    vis = assess_visibility(lumen, kidney_masks, zooms)
    rep = dict(method="HU threshold + skeleton (classical, excretory phase only)", lumen=info, visibility=vis)
    if not vis["visible"]:
        rep["sides"], rep["warnings"] = {}, [vis["reason"]]
        return {}, rep, lumen
    sides, r2 = extract_tree(lumen, kidney_masks, affine)
    rep.update(r2)
    return sides, rep, lumen
