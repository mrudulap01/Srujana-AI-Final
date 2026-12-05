"""
Pure-NumPy/SciPy geometry helpers (no pydicom / nibabel needed, so they are unit-testable anywhere).

Conventions
-----------
* DICOM patient space is LPS+  (+x = patient Left, +y = Posterior, +z = Superior), millimetres.
* SurgiTwin contract (Member 2, Contract 1) is RAS+ (+x = Right, +y = Anterior, +z = Superior), mm.
* Volume arrays are indexed [i, j, k] = [column, row, slice] (NIfTI style), NOT DICOM [row, col].
* `affine` maps voxel index (i, j, k, 1) -> world mm.
"""
from __future__ import annotations

import numpy as np
from scipy import ndimage

LPS_TO_RAS = np.diag([-1.0, -1.0, 1.0, 1.0])


class GeometryError(ValueError):
    """Raised when slice geometry is unusable (e.g. degenerate orientation, oblique volume)."""


# --------------------------------------------------------------------------- slice ordering
def slice_normal(iop) -> np.ndarray:
    iop = np.asarray(iop, dtype=float)
    n = np.cross(iop[:3], iop[3:6])
    norm = np.linalg.norm(n)
    if norm < 1e-6:
        raise GeometryError("ImageOrientationPatient is degenerate (row and column vectors parallel)")
    return n / norm


def sort_by_position(ipps, iop):
    """Order slices by distance along the slice normal (NOT by InstanceNumber).
    Returns (order, sorted_distances_mm)."""
    n = slice_normal(iop)
    d = np.asarray(ipps, dtype=float) @ n
    order = np.argsort(d, kind="stable")
    return order, d[order]


def analyse_slice_positions(dists, rel_tol: float = 0.05, dup_tol_mm: float = 1e-3) -> dict:
    """Inspect sorted slice distances: spacing, duplicates, gaps, non-uniformity."""
    dists = np.asarray(dists, dtype=float)
    if dists.size < 2:
        raise GeometryError("need at least 2 slices to build a 3D volume")
    diffs = np.diff(dists)
    dup_idx = np.where(diffs < dup_tol_mm)[0].tolist()
    good = diffs[diffs >= dup_tol_mm]
    if good.size == 0:
        raise GeometryError("all slices share the same position")
    spacing = float(np.median(good))
    gap_idx = np.where(diffs > spacing * 1.5)[0].tolist()  # > 1.5x median => missing slice(s)
    max_dev = float(np.max(np.abs(good - spacing)) / spacing)
    return dict(
        spacing_mm=spacing,
        n_slices=int(dists.size),
        duplicate_positions=dup_idx,
        gap_after_index=gap_idx,
        max_relative_deviation=max_dev,
        uniform=(max_dev <= rel_tol and not gap_idx and not dup_idx),
    )


def gantry_tilt_deg(ipps_sorted, iop) -> float:
    """Angle between the actual slice-to-slice vector and the slice normal. ~0 for untilted scans."""
    ipps_sorted = np.asarray(ipps_sorted, dtype=float)
    v = ipps_sorted[-1] - ipps_sorted[0]
    nv = np.linalg.norm(v)
    if nv < 1e-6:
        return 0.0
    c = abs(float(np.dot(v / nv, slice_normal(iop))))
    return float(np.degrees(np.arccos(min(1.0, c))))


# --------------------------------------------------------------------------- affines
def build_affine_ras(iop, ipp_first, ipp_last, pixel_spacing, n_slices) -> np.ndarray:
    """Voxel->RAS-mm affine from DICOM tags. Handles gantry tilt (shear) because the k-column is the
    true slice-to-slice vector, not the normal.
    pixel_spacing = DICOM (row spacing, column spacing) = (spacing along j, spacing along i)."""
    iop = np.asarray(iop, dtype=float)
    ipp_first = np.asarray(ipp_first, dtype=float)
    ipp_last = np.asarray(ipp_last, dtype=float)
    row_dir, col_dir = iop[:3], iop[3:6]  # row_dir = direction of increasing COLUMN index (i)
    di = row_dir * float(pixel_spacing[1])
    dj = col_dir * float(pixel_spacing[0])
    dk = (ipp_last - ipp_first) / (n_slices - 1)
    lps = np.eye(4)
    lps[:3, 0], lps[:3, 1], lps[:3, 2], lps[:3, 3] = di, dj, dk, ipp_first
    return LPS_TO_RAS @ lps


def voxel_spacing(affine) -> np.ndarray:
    return np.linalg.norm(np.asarray(affine)[:3, :3], axis=0)


def obliquity_deg(affine) -> float:
    """Largest angle (deg) between any voxel axis and its nearest world axis. 0 = axis aligned."""
    R = np.asarray(affine)[:3, :3]
    Rn = R / np.linalg.norm(R, axis=0)
    return float(np.degrees(np.arccos(np.clip(np.max(np.abs(Rn), axis=0), 0, 1))).max())


def axcodes(affine) -> tuple:
    """Orientation codes of voxel axes, e.g. ('R','A','S'). Pure-NumPy equivalent of nibabel.aff2axcodes."""
    R = np.asarray(affine)[:3, :3]
    Rn = R / np.linalg.norm(R, axis=0)
    out = []
    for i in range(3):
        w = int(np.argmax(np.abs(Rn[:, i])))
        pos = Rn[w, i] >= 0
        out.append((("R", "L"), ("A", "P"), ("S", "I"))[w][0 if pos else 1])
    return tuple(out)


# --------------------------------------------------------------------------- reorientation (no interpolation)
def reorient_to_ras(data: np.ndarray, affine: np.ndarray, max_oblique_deg: float = 1.0):
    """Permute/flip axes so voxel axes are (R, A, S) with positive spacing. Lossless.
    Raises GeometryError if the volume is oblique (use resample_to_axis_aligned first)."""
    A = np.asarray(affine, dtype=float)
    if obliquity_deg(A) > max_oblique_deg:
        raise GeometryError(f"volume is oblique ({obliquity_deg(A):.2f} deg); resample_to_axis_aligned first")
    R = A[:3, :3]
    Rn = R / np.linalg.norm(R, axis=0)
    perm = np.argmax(np.abs(Rn), axis=0)  # world axis of each voxel axis
    if sorted(perm.tolist()) != [0, 1, 2]:
        raise GeometryError("voxel axes do not map one-to-one onto world axes")
    order = [int(np.where(perm == w)[0][0]) for w in range(3)]  # voxel axis feeding world axis w
    out = np.transpose(data, order)
    new = np.eye(4)
    t = A[:3, 3].copy()
    for w in range(3):
        i = order[w]
        col = A[:3, i].copy()
        if Rn[w, i] < 0:  # flip this axis
            t = t + col * (data.shape[i] - 1)
            col = -col
            out = np.flip(out, axis=w)
        new[:3, w] = col
    new[:3, 3] = t
    return np.ascontiguousarray(out), new


# --------------------------------------------------------------------------- resampling (interpolating)
def resample_to_axis_aligned(data, affine, spacing=None, order: int = 1, cval: float = -1024.0):
    """Resample onto a RAS+ axis-aligned grid covering the same physical extent.
    Used for oblique scans and for gantry-tilt (shear) correction. Linear interpolation by default."""
    A = np.asarray(affine, dtype=float)
    shape = np.array(data.shape[:3])
    corners = np.array([[i, j, k, 1.0] for i in (0, shape[0] - 1) for j in (0, shape[1] - 1)
                        for k in (0, shape[2] - 1)]).T
    wc = (A @ corners)[:3]
    lo, hi = wc.min(axis=1), wc.max(axis=1)
    sp = np.asarray(spacing if spacing is not None else voxel_spacing(A), dtype=float)
    if sp.size == 1:
        sp = np.repeat(sp, 3)
    new_shape = np.maximum(np.ceil((hi - lo) / sp).astype(int) + 1, 1)
    new_aff = np.diag([sp[0], sp[1], sp[2], 1.0])
    new_aff[:3, 3] = lo
    M = np.linalg.inv(A) @ new_aff  # output voxel -> world -> input voxel
    out = ndimage.affine_transform(
        data.astype(np.float32), M[:3, :3], offset=M[:3, 3], output_shape=tuple(int(s) for s in new_shape),
        order=order, mode="constant", cval=cval)
    return out, new_aff


def resample_spacing(data, affine, new_spacing, order: int = 1, cval: float = -1024.0):
    """Change voxel size of an already RAS-aligned volume, keeping the physical field of view.
    Output voxel 0 is centred on the centre of the block of input voxels it replaces."""
    A = np.asarray(affine, dtype=float)
    old = voxel_spacing(A)
    new = np.broadcast_to(np.asarray(new_spacing, dtype=float), (3,))
    s = new / old
    new_shape = np.maximum(np.round(np.array(data.shape[:3]) / s).astype(int), 1)
    off = (s - 1.0) / 2.0
    out = ndimage.affine_transform(data.astype(np.float32), np.diag(s), offset=off,
                                   output_shape=tuple(int(x) for x in new_shape), order=order,
                                   mode="constant", cval=cval)
    new_aff = A.copy()
    new_aff[:3, :3] = A[:3, :3] * s[None, :]
    new_aff[:3, 3] = A[:3, 3] + A[:3, :3] @ off
    return out, new_aff


def voxel_to_world(affine, ijk) -> np.ndarray:
    ijk = np.atleast_2d(np.asarray(ijk, dtype=float))
    return (np.asarray(affine) @ np.c_[ijk, np.ones(len(ijk))].T)[:3].T
