"""Plant ONE known stone into a real CT (e.g. a KiTS23 case) so you can test stone detection without a stone dataset.
Truth is written to <out>.truth.json; compare with compare_truth.py after running run_auto.py on the new file.

  python inject_stone.py imaging.nii.gz kidney_mask.nii.gz stone_ct.nii.gz --size-mm 9 6 5 --hu 900 --rot-deg 30 --offset-mm 3 -2 4
kidney_mask: any mask of ONE kidney (e.g. from KiTS segmentation == 1, or TotalSegmentator kidney_right.nii.gz).
The stone is centred at the kidney-mask centroid + offset (mm, scanner RAS). Edges are blurred ~0.5 voxel like a real scan.
"""
import argparse, json
import nibabel as nib, numpy as np
from scipy import ndimage as ndi

ap = argparse.ArgumentParser()
ap.add_argument("ct"); ap.add_argument("kidney_mask"); ap.add_argument("out")
ap.add_argument("--size-mm", type=float, nargs=3, default=[9, 6, 5], metavar=("X", "Y", "Z"), help="full axis lengths")
ap.add_argument("--hu", type=float, default=900.0)
ap.add_argument("--rot-deg", type=float, default=0.0, help="rotation about the S axis")
ap.add_argument("--offset-mm", type=float, nargs=3, default=[0, 0, 0])
a = ap.parse_args()

ct = nib.load(a.ct); m = nib.load(a.kidney_mask)
data = np.asanyarray(ct.dataobj).astype(np.float32); A = ct.affine
mk = np.asanyarray(m.dataobj) > 0
if mk.shape != data.shape or not np.allclose(m.affine, A, atol=1e-3):
    raise SystemExit("kidney mask must be on the same grid as the CT (shape + affine)")
centre = nib.affines.apply_affine(A, np.argwhere(mk).mean(0)) + np.array(a.offset_mm)
ax = np.array(a.size_mm) / 2.0
pad = int(np.ceil(max(a.size_mm) / np.abs(np.diag(A)[:3]).min())) + 4
ci = np.rint(nib.affines.apply_affine(np.linalg.inv(A), centre)).astype(int)
lo = np.maximum(ci - pad, 0); hi = np.minimum(ci + pad + 1, data.shape)
ii = np.stack(np.meshgrid(*[np.arange(l, h) for l, h in zip(lo, hi)], indexing="ij"), -1).reshape(-1, 3)
p = nib.affines.apply_affine(A, ii) - centre
t = np.radians(a.rot_deg); R = np.array([[np.cos(t), np.sin(t), 0], [-np.sin(t), np.cos(t), 0], [0, 0, 1]])
q = p @ R.T
inside = ((q / ax) ** 2).sum(1) <= 1.0
blk = inside.reshape(hi - lo)
sl = tuple(slice(l, h) for l, h in zip(lo, hi))
frac = ndi.gaussian_filter(blk.astype(np.float32), 0.5)
if not (mk[sl] & blk).any():
    raise SystemExit("stone would be outside the kidney mask: change --offset-mm")
data[sl] = data[sl] * (1 - frac) + a.hu * frac
zooms = np.array(ct.header.get_zooms()[:3], float)
truth = dict(centre_ras_mm=[round(float(x), 2) for x in centre], size_mm=a.size_mm, hu=a.hu, rot_deg=a.rot_deg,
             volume_mm3=round(float(4 / 3 * np.pi * ax.prod()), 2), voxel_mm=zooms.tolist(),
             note="ras coordinates are scanner RAS (nibabel world space) of the ORIGINAL file")
nib.save(nib.Nifti1Image(np.rint(data).astype(np.int16), A, ct.header), a.out)
json.dump(truth, open(a.out + ".truth.json", "w"), indent=2)
print("planted stone:", truth)
