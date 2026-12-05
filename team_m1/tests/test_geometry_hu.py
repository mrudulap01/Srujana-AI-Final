"""Dependency-light tests (NumPy + SciPy only). Run with pytest, or `python scripts/run_pure_tests.py`."""
import itertools

import numpy as np

from surgitwin_ct import geometry as g
from surgitwin_ct import hu as H


def _iop_axial_lps():  # standard axial: rows run toward patient LEFT (+x LPS), cols toward POSTERIOR (+y LPS)
    return [1, 0, 0, 0, 1, 0]


# ------------------------------------------------------------------ slice ordering / spacing
def test_sort_by_position_ignores_instance_order():
    ipps = [[-100, -100, z] for z in (30.0, 0.0, 20.0, 10.0)]  # shuffled
    order, d = g.sort_by_position(ipps, _iop_axial_lps())
    assert list(order) == [1, 3, 2, 0]
    assert np.allclose(d, [0, 10, 20, 30])


def test_sort_reversed_head_first_vs_feet_first():
    ipps = [[0, 0, z] for z in (50, 40, 30, 20)]  # descending
    order, d = g.sort_by_position(ipps, _iop_axial_lps())
    assert np.all(np.diff(d) > 0)


def test_slice_spacing_uniform_and_gap_and_duplicate():
    r = g.analyse_slice_positions([0, 1, 2, 3, 4])
    assert r["uniform"] and abs(r["spacing_mm"] - 1) < 1e-9
    r = g.analyse_slice_positions([0, 1, 2, 4, 5])  # slice at 3 missing
    assert not r["uniform"] and r["gap_after_index"] == [2]
    r = g.analyse_slice_positions([0, 1, 1, 2, 3])  # duplicate
    assert not r["uniform"] and r["duplicate_positions"] == [1]


def test_degenerate_orientation_rejected():
    try:
        g.slice_normal([1, 0, 0, 1, 0, 0])
    except g.GeometryError:
        return
    raise AssertionError("expected GeometryError")


# ------------------------------------------------------------------ affine from DICOM tags
def test_build_affine_ras_axial_and_voxel_spacing_order():
    # DICOM PixelSpacing = (row spacing = along j, col spacing = along i) -> deliberately different
    iop, ps, n = _iop_axial_lps(), (0.7, 0.9), 11
    first, last = [-100.0, -80.0, -50.0], [-100.0, -80.0, 50.0]
    A = g.build_affine_ras(iop, first, last, ps, n)
    assert np.allclose(g.voxel_spacing(A), [0.9, 0.7, 10.0])
    # LPS (-100,-80,-50) -> RAS (100, 80, -50)
    assert np.allclose(A[:3, 3], [100.0, 80.0, -50.0])
    # increasing column index goes toward patient LEFT = -x in RAS
    assert A[0, 0] < 0 and A[1, 1] < 0 and A[2, 2] > 0
    assert g.axcodes(A) == ("L", "P", "S")


def test_gantry_tilt_detection():
    iop = _iop_axial_lps()
    straight = [[0, 0, z] for z in range(0, 50, 5)]
    assert g.gantry_tilt_deg(straight, iop) < 1e-6
    t = np.radians(20)  # tilted: slices stepped along y as well as z
    tilted = [[0, 5 * np.sin(t) * k, 5 * np.cos(t) * k] for k in range(10)]
    assert abs(g.gantry_tilt_deg(tilted, iop) - 20) < 1e-6


# ------------------------------------------------------------------ reorientation
def _asym_volume():
    rng = np.random.default_rng(0)
    return rng.integers(-1000, 1500, size=(5, 6, 7)).astype(np.int16)


def test_reorient_is_lossless_for_all_48_axis_orientations():
    data = _asym_volume()
    base = np.diag([1.5, 1.0, 2.0, 1.0])
    base[:3, 3] = [-10, 20, 30]
    # build every signed permutation of the voxel axes
    for perm in itertools.permutations(range(3)):
        for signs in itertools.product([1, -1], repeat=3):
            P = np.zeros((4, 4))
            P[3, 3] = 1
            for vox_axis, (w, s) in enumerate(zip(perm, signs)):
                P[w, vox_axis] = s * base[w, w]
            P[:3, 3] = [-10, 20, 30]
            # random point: world position of voxel (1,2,3) must be unchanged in the output grid
            out, A2 = g.reorient_to_ras(data, P)
            assert g.axcodes(A2) == ("R", "A", "S"), (perm, signs)
            assert np.all(np.diag(A2)[:3] > 0)
            # every voxel keeps its value at the same physical location
            for ijk in [(0, 0, 0), (1, 2, 3), (4, 5, 6)]:
                w = g.voxel_to_world(P, ijk)[0]
                ijk2 = np.rint(np.linalg.inv(A2) @ np.r_[w, 1])[:3].astype(int)
                assert out[tuple(ijk2)] == data[ijk], (perm, signs, ijk)


def test_oblique_volume_rejected_by_lossless_reorient():
    th = np.radians(15)
    A = np.eye(4)
    A[:3, :3] = np.array([[np.cos(th), -np.sin(th), 0], [np.sin(th), np.cos(th), 0], [0, 0, 1]])
    try:
        g.reorient_to_ras(np.zeros((4, 4, 4)), A)
    except g.GeometryError:
        return
    raise AssertionError("expected GeometryError")


# ------------------------------------------------------------------ resampling keeps physical location
def _blob(shape, centre_vox, r=3):
    ii, jj, kk = np.indices(shape)
    d2 = (ii - centre_vox[0]) ** 2 + (jj - centre_vox[1]) ** 2 + (kk - centre_vox[2]) ** 2
    v = np.full(shape, -1000.0, dtype=np.float32)
    v[d2 <= r * r] = 1000.0
    return v


def _hot_centroid_world(vol, A, thr=0.0):
    idx = np.argwhere(vol > thr)
    return g.voxel_to_world(A, idx).mean(axis=0)


def test_resample_spacing_preserves_world_position_and_volume():
    A = np.diag([1.0, 1.0, 3.0, 1.0])
    A[:3, 3] = [-30, -40, 12]
    vol = _blob((60, 60, 20), (30, 25, 10), r=6)
    c0 = _hot_centroid_world(vol, A)
    out, A2 = g.resample_spacing(vol, A, [1.0, 1.0, 1.0])
    assert np.allclose(g.voxel_spacing(A2), 1.0)
    c1 = _hot_centroid_world(out, A2)
    assert np.linalg.norm(c0 - c1) < 0.6, (c0, c1)  # sub-voxel agreement
    v0 = (vol > 0).sum() * abs(np.linalg.det(A[:3, :3]))
    v1 = (out > 0).sum() * abs(np.linalg.det(A2[:3, :3]))
    assert abs(v1 - v0) / v0 < 0.15


def test_gantry_tilt_correction_by_resampling_preserves_world_position():
    # build a sheared affine (tilt 20 deg) and verify the corrected grid keeps the blob where it was
    t = np.radians(20)
    A = np.eye(4)
    A[:3, 0], A[:3, 1], A[:3, 2] = [1, 0, 0], [0, 1, 0], [0, 3 * np.sin(t), 3 * np.cos(t)]
    A[:3, 3] = [-20, -20, 0]
    vol = _blob((40, 40, 30), (20, 20, 15), r=5)
    c0 = _hot_centroid_world(vol, A)
    out, A2 = g.resample_to_axis_aligned(vol, A, spacing=[1, 1, 1])
    assert g.obliquity_deg(A2) < 1e-9 and g.axcodes(A2) == ("R", "A", "S")
    c1 = _hot_centroid_world(out, A2)
    assert np.linalg.norm(c0 - c1) < 0.8, (c0, c1)


# ------------------------------------------------------------------ HU conversion
def test_hu_conversion_scalar():
    stored = np.array([[[0, 1024, 2048, 4095]]], dtype=np.uint16)
    hu, info = H.to_hu(stored, 1.0, -1024.0)
    assert hu.dtype == np.int16 and list(hu.ravel()) == [-1024, 0, 1024, 3071]
    assert info["clipped_voxels"] == 0


def test_hu_conversion_non_integral_slope_gives_float32():
    stored = np.array([[[100, 200]]], dtype=np.int16)
    hu, info = H.to_hu(stored, 0.5, -10.0, clip=None)
    assert hu.dtype == np.float32 and np.allclose(hu.ravel(), [40.0, 90.0])


def test_hu_per_slice_rescale_and_input_untouched():
    stored = np.full((2, 2, 3), 1000, dtype=np.int16)
    before = stored.copy()
    hu, _ = H.to_hu(stored, slope=np.array([1.0, 1.0, 2.0]), intercept=np.array([-1024.0, -1000.0, -1024.0]))
    assert np.all(hu[..., 0] == -24) and np.all(hu[..., 1] == 0) and np.all(hu[..., 2] == 976)
    assert np.array_equal(stored, before)  # original pixel data preserved


def test_hu_padding_and_clipping():
    stored = np.array([[[-2000, 0, 5000]]], dtype=np.int16)
    hu, info = H.to_hu(stored, 1.0, 0.0, pad_value=-2000)
    assert hu[0, 0, 0] == -1024 and info["padding_voxels_replaced"] == 1
    assert hu[0, 0, 2] == 3071 and info["clipped_voxels"] == 1


def test_hu_zero_slope_rejected():
    try:
        H.to_hu(np.zeros((1, 1, 1)), 0.0, 0.0)
    except ValueError:
        return
    raise AssertionError


def test_verify_hu_flags_raw_pixels_and_windowed():
    probs, _ = H.verify_hu(np.array([0, 100, 4000]))
    assert probs  # raw stored pixels: no negatives
    probs, warns = H.verify_hu(np.array([-1000, 0, 100]))
    assert not probs and warns  # no bone range -> warning only
    probs, _ = H.verify_hu(np.array([-1000.0, np.nan]))
    assert probs
