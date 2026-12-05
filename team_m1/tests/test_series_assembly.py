"""End-to-end test of validate_series + assemble_volume using fake DICOM headers (no pydicom needed).
Ground truth lives in RAS world mm; we synthesise DICOM-style slices (LPS, shuffled, rescale 1/-1024)
and check the pipeline puts everything back where it belongs - in particular NO left/right mirroring."""
from types import SimpleNamespace as NS

import numpy as np

from surgitwin_ct import dicom_io as dio
from surgitwin_ct import geometry as g
from surgitwin_ct.pipeline import assemble_volume

BLOBS = [  # (RAS centre mm, radius mm, HU)   asymmetric on purpose: big one on patient RIGHT (+x)
    ((60.0, -30.0, 10.0), 8.0, 1000.0),
    ((-55.0, -30.0, -5.0), 4.0, 700.0),
]


def _hu_at(ras):  # ras: (3, ...) world mm
    out = np.full(ras.shape[1:], -1000.0)
    out[(ras[0] ** 2 + ras[1] ** 2) < 72 ** 2] = 40.0
    for c, r, hu in BLOBS:
        d2 = (ras[0] - c[0]) ** 2 + (ras[1] - c[1]) ** 2 + (ras[2] - c[2]) ** 2
        out[d2 <= r * r] = hu
    return out


def make_series(n=40, dz=2.0, px=(1.0, 1.0), rows=160, cols=160, tilt_deg=0.0, feet_first=False,
                seed=0, uid="1.2.3"):
    """Returns (headers, stored_arrays) in SHUFFLED instance order. Stored arrays are [row, col] uint16."""
    th = np.radians(tilt_deg)
    row_dir = np.array([1.0, 0, 0])
    col_dir = np.array([0.0, np.cos(th), -np.sin(th)])
    x0, y0 = -80.0, -80.0
    zs = (np.arange(n) * dz - n * dz / 2.0)[::-1 if feet_first else 1]
    rr, cc = np.meshgrid(np.arange(rows), np.arange(cols), indexing="ij")
    headers, arrays = [], []
    for z in zs:
        ipp = np.array([x0, y0, z])
        lps = (ipp[:, None, None] + cc[None] * px[1] * row_dir[:, None, None]
               + rr[None] * px[0] * col_dir[:, None, None])
        ras = np.stack([-lps[0], -lps[1], lps[2]])
        stored = (_hu_at(ras) + 1024).astype(np.uint16)
        arrays.append(stored)
        headers.append(NS(Modality="CT", SeriesInstanceUID=uid, FrameOfReferenceUID="9.9", Rows=rows, Columns=cols,
                          ImagePositionPatient=list(ipp), ImageOrientationPatient=[*row_dir, *col_dir],
                          PixelSpacing=list(px), SliceThickness=dz, RescaleSlope=1.0, RescaleIntercept=-1024.0,
                          SOPInstanceUID=f"1.{len(headers)}", PatientName="", PatientBirthDate=""))
    perm = np.random.default_rng(seed).permutation(n)  # shuffle: InstanceNumber/file order is meaningless
    return [headers[i] for i in perm], [arrays[i] for i in perm]


def _run(**kw):
    headers, arrays = make_series(**kw)
    rep = dio.validate_series(headers)
    assert rep.ok, rep.problems
    stored = np.stack([arrays[i].T for i in rep.order], axis=2)  # [i(col), j(row), k]
    return rep, *assemble_volume(stored, rep)


def _centroids(hu, A):
    idx = np.argwhere(hu > 500)
    w = g.voxel_to_world(A, idx)
    return w[w[:, 0] > 0].mean(axis=0), w[w[:, 0] < 0].mean(axis=0), int((w[:, 0] > 0).sum()), int((w[:, 0] < 0).sum())


def _assert_geometry(hu, A, tol=1.5):
    assert g.axcodes(A) == ("R", "A", "S") and np.all(np.diag(A)[:3] > 0)
    right, left, n_right, n_left = _centroids(hu, A)
    assert np.allclose(right, BLOBS[0][0], atol=tol), right
    assert np.allclose(left, BLOBS[1][0], atol=tol), left
    assert n_right > 3 * n_left  # big blob on +x = patient RIGHT. If this fails the data are mirrored.


def test_basic_axial_no_mirroring_and_hu():
    rep, hu, A, notes = _run()
    assert hu.dtype == np.int16 and hu.min() == -1000 and hu.max() == 1000
    assert abs(rep.gantry_tilt_deg) < 1e-6 and not notes["gantry_tilt_corrected"]
    _assert_geometry(hu, A)
    assert np.allclose(g.voxel_spacing(A), [1.0, 1.0, 2.0])


def test_feet_first_ordering_still_correct():
    rep, hu, A, _ = _run(feet_first=True)
    _assert_geometry(hu, A)


def test_gantry_tilt_detected_and_corrected():
    rep, hu, A, notes = _run(tilt_deg=15.0, n=60, dz=2.0)
    assert abs(rep.gantry_tilt_deg - 15.0) < 0.1
    assert notes["gantry_tilt_corrected"] and notes["resampled"]
    assert g.obliquity_deg(A) < 1e-9
    _assert_geometry(hu, A, tol=2.0)


def test_instance_shuffle_independent():
    a = _run(seed=1)[1]
    b = _run(seed=2)[1]
    assert np.array_equal(a, b)


# ------------------------------------------------------------------ invalid datasets must be rejected clearly
def test_missing_slice_detected():
    headers, _ = make_series()
    hs = sorted(headers, key=lambda h: h.ImagePositionPatient[2])
    del hs[15]
    rep = dio.validate_series(hs)
    assert not rep.ok and any("missing slice" in p for p in rep.problems)


def test_duplicate_slice_detected():
    headers, _ = make_series()
    rep = dio.validate_series(headers + [headers[3]])
    assert not rep.ok and any("duplicate" in p for p in rep.problems)


def test_mixed_orientation_rejected():
    headers, _ = make_series()
    headers[5].ImageOrientationPatient = [0, 1, 0, 1, 0, 0]
    assert not dio.validate_series(headers).ok


def test_mixed_matrix_rejected():
    headers, _ = make_series()
    headers[2].Rows = 128
    assert not dio.validate_series(headers).ok


def test_missing_required_tag_rejected():
    headers, _ = make_series()
    del headers[0].ImagePositionPatient
    rep = dio.validate_series(headers)
    assert not rep.ok and "ImagePositionPatient" in rep.problems[0]


def test_non_ct_and_too_few_slices_rejected():
    headers, _ = make_series()
    headers[0].Modality = "MR"
    assert not dio.validate_series(headers).ok
    headers, _ = make_series(n=5)
    assert not dio.validate_series(headers).ok


def test_zero_slope_rejected_and_missing_rescale_warns():
    headers, _ = make_series()
    headers[0].RescaleSlope = 0.0
    assert not dio.validate_series(headers).ok
    headers, _ = make_series()
    for h in headers:
        del h.RescaleSlope
    rep = dio.validate_series(headers)
    assert rep.ok and any("RescaleSlope" in w for w in rep.warnings)


def test_phi_warning_and_contrast_inference():
    headers, _ = make_series()
    headers[0].PatientName = "DOE^JOHN"
    headers[0].SeriesDescription = "Abdomen Non-Contrast"
    rep = dio.validate_series(headers)
    assert rep.contrast_phase == "non_contrast" and any("de-identified" in w for w in rep.warnings)
    headers[0].SeriesDescription = "Abdomen"
    assert dio.validate_series(headers).contrast_phase == "unknown"  # never guess "non_contrast"


def test_coarse_spacing_warns():
    rep = dio.validate_series(make_series(dz=6.0)[0])
    assert rep.ok and any("coarse" in w for w in rep.warnings)
