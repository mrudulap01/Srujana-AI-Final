#!/usr/bin/env python3
"""
SYNTHETIC excretory-phase case: the synthetic CT plus contrast-filled collecting system painted along KNOWN
centerlines (the generic placeholder anatomy), so Module 4 can be tested against a ground truth.

  python tools/make_excretory_case.py --src test_data/synthetic_case_001 --out test_data/synthetic_excretory_001

gt/: kidney masks, stones_labels, bone.nii.gz (exclusion mask), lumen.nii.gz, centerlines_gt.json
This proves the CODE works. It says nothing about real excretory CT (real contrast is patchy, mixes with bowel,
bladder, bone and calcifications).
"""
import argparse, datetime, json, os, shutil, sys
import numpy as np, nibabel as nib
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HERE); sys.path.insert(0, os.path.join(HERE, ".."))
import make_synthetic_case as msc
from surgitwin_recon import centerline as cl, export, generic_collecting_system as gcs


def paint_lumen(shape, affine, doc):
    inv = np.linalg.inv(affine); zooms = np.sqrt((affine[:3, :3] ** 2).sum(axis=0))
    lum = np.zeros(shape, bool)
    for s in doc["sides"].values():
        for p in [s["ureter"]] + s["calyces"]:
            pts = export.glb_m_to_ras_mm(np.array(p["points_m"])); rad = np.array(p["radii_m"]) * 1e3
            for q, r in zip(pts, rad):
                c = (inv @ np.append(q, 1.0))[:3]; half = np.ceil(r / zooms).astype(int) + 1
                lo = np.maximum(np.floor(c).astype(int) - half, 0); hi = np.minimum(np.floor(c).astype(int) + half + 1, shape)
                ii, jj, kk = np.meshgrid(*[np.arange(l, h) for l, h in zip(lo, hi)], indexing="ij")
                w = (affine @ np.stack([ii.ravel(), jj.ravel(), kk.ravel(), np.ones(ii.size)]))[:3].T
                inside = (np.linalg.norm(w - q, axis=1) <= r).reshape(ii.shape)
                lum[lo[0]:hi[0], lo[1]:hi[1], lo[2]:hi[2]] |= inside
    return lum


def main():
    ap = argparse.ArgumentParser(); ap.add_argument("--src", default="test_data/synthetic_case_001")
    ap.add_argument("--out", default="test_data/synthetic_excretory_001"); ap.add_argument("--contrast-hu", type=float, default=380.0)
    a = ap.parse_args()
    img = nib.load(os.path.join(a.src, "ct_volume.nii.gz")); hu = np.asanyarray(img.dataobj).astype(np.float32); aff = img.affine
    gtd = os.path.join(a.src, "gt"); truth = json.load(open(os.path.join(gtd, "ground_truth.json")))
    kid = {k: np.asanyarray(nib.load(os.path.join(gtd, f"{k}.nii.gz")).dataobj) > 0 for k in ("kidney_right", "kidney_left")}
    stl = np.asanyarray(nib.load(os.path.join(gtd, "stones_labels.nii.gz")).dataobj)
    stones = [dict(id=f"stone_{t['id']:03d}", parent_kidney=f"kidney_{t['side']}", centroid_mm=t["centre_mm"],
                   volume_mm3=t["analytic_volume_mm3"]) for t in truth["stones"]]
    sides, _ = gcs.generate(kid, stones, aff, hu.shape)
    doc = cl.build_document("ST-TEST-SYN", "STUDY-SYN-EXCR", sides, True, ["GROUND-TRUTH centerlines of a synthetic case"], "make_excretory_case")
    lum = paint_lumen(hu.shape, aff, doc)
    rng = np.random.default_rng(11)
    paint = lum & (stl == 0)
    hu[paint] = a.contrast_hu + rng.normal(0, 8, paint.sum())
    hu = np.clip(np.rint(hu), -1024, 3071).astype(np.int16)
    # bone exclusion mask = the generator's spine ellipsoid
    nx, ny, nz = hu.shape; ii, jj, kk = np.meshgrid(np.arange(nx), np.arange(ny), np.arange(nz), indexing="ij")
    world = np.tensordot(aff[:3, :3].astype(np.float32), np.stack([ii, jj, kk]).astype(np.float32), axes=(1, 0)) + aff[:3, 3].astype(np.float32)[:, None, None, None]
    bone = msc.ellipsoid_mask(world, (0, -55, 0), (22, 20, 400))
    os.makedirs(os.path.join(a.out, "gt"), exist_ok=True)
    msc._save(hu, aff, os.path.join(a.out, "ct_volume.nii.gz"), np.int16)
    for name, arr in dict(kidney_right=kid["kidney_right"], kidney_left=kid["kidney_left"], stones_labels=stl, bone=bone, lumen=lum).items():
        msc._save(arr.astype(np.uint16 if name == "stones_labels" else np.uint8), aff, os.path.join(a.out, "gt", f"{name}.nii.gz"))
    json.dump(doc, open(os.path.join(a.out, "gt", "centerlines_gt.json"), "w"), indent=1)
    shutil.copy(os.path.join(gtd, "ground_truth.json"), os.path.join(a.out, "gt", "ground_truth.json"))
    meta = json.load(open(os.path.join(a.src, "ct_metadata.json")))
    meta.update(study_id="STUDY-SYN-EXCR", scan={"contrast_phase": "excretory", "slice_thickness_mm": 2.0},
                data_warning="SYNTHETIC TEST DATA - excretory phase painted on a synthetic volume",
                created_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"), produced_by="tools/make_excretory_case.py")
    json.dump(meta, open(os.path.join(a.out, "ct_metadata.json"), "w"), indent=2)
    print(f"Wrote {a.out}: lumen {int(lum.sum())} voxels ({lum.sum()*np.prod(img.header.get_zooms()):.0f} mm3), contrast {a.contrast_hu} HU")


if __name__ == "__main__":
    main()
