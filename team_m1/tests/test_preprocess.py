import numpy as np

from surgitwin_ct import geometry as g
from surgitwin_ct import preprocess as P


def _phantom():
    A = np.diag([1.0, 1.0, 2.0, 1.0]); A[:3, 3] = [-30, -30, -20]
    rng = np.random.default_rng(1)
    v = np.full((60, 60, 30), -1000.0, np.float32)
    ii, jj, kk = np.indices(v.shape)
    v[((ii - 30) ** 2 + (jj - 30) ** 2 + ((kk - 15) * 2) ** 2) <= 20 ** 2] = 40.0   # soft tissue ball
    v[((ii - 35) ** 2 + (jj - 28) ** 2 + ((kk - 15) * 2) ** 2) <= 4 ** 2] = 900.0   # "stone"
    v += rng.normal(0, 10, v.shape).astype(np.float32)
    return v, A


def test_window_range_and_primary_untouched():
    v, _ = _phantom()
    before = v.copy()
    w = P.window(v, 40, 400)
    assert w.min() >= 0 and w.max() <= 1 and w.dtype == np.float32
    assert np.array_equal(v, before)


def test_denoise_reduces_noise_but_preserves_stone():
    v, A = _phantom()
    d = P.denoise(v, "gaussian", sigma_mm=0.7, spacing=g.voxel_spacing(A))
    rep = P.compare_volumes(v, A, d, A, stone_hu=470.0)  # 470 = half-max of the 900 HU phantom stone
    assert rep["same_grid"] and rep["interior_noise_std_processed"] < 0.6 * rep["interior_noise_std_original"]
    ok, why = P.acceptable(rep)
    assert ok, why


def test_fixed_low_threshold_exaggerates_small_stone_after_denoise():
    """Documents WHY the primary volume is never denoised: at a fixed low threshold a smoothed stone grows."""
    v, A = _phantom()
    d = P.denoise(v, "gaussian", sigma_mm=0.7, spacing=g.voxel_spacing(A))
    low = P.compare_volumes(v, A, d, A, stone_hu=200.0)
    half = P.compare_volumes(v, A, d, A, stone_hu=470.0)
    assert abs(low["dense_volume_change_pct"]) > abs(half["dense_volume_change_pct"])


def test_aggressive_blur_is_flagged():
    v, A = _phantom()
    d = P.denoise(v, "gaussian", sigma_mm=6.0, spacing=g.voxel_spacing(A))  # far too strong
    rep = P.compare_volumes(v, A, d, A, stone_hu=470.0)
    ok, why = P.acceptable(rep)
    assert not ok and why


def test_isotropic_resample_preserves_stone_location_and_volume():
    v, A = _phantom()
    iso, A2 = P.make_isotropic(v, A)
    assert np.allclose(g.voxel_spacing(A2), 1.0)
    rep = P.compare_volumes(v, A, iso, A2, stone_hu=470.0)
    assert not rep["same_grid"]
    assert rep["dense_centroid_shift_mm"] < 0.7, rep["dense_centroid_shift_mm"]
    assert abs(rep["dense_volume_change_pct"]) < 15
