"""Runs the REAL pipeline code (scan, select, validate, preserve, load, HU, geometry, export, delivery check)
using stand-ins for pydicom/nibabel. Skipped when the real libraries exist (test_pipeline_dicom.py covers that)."""
import hashlib
import importlib
import json
import os
import shutil
import sys
import tempfile

import numpy as np

from surgitwin_ct import geometry as g
from tests.stubs import nibabel_stub, pydicom_stub
from tests.test_series_assembly import BLOBS, make_series


def _have_real():
    for m in ("pydicom", "nibabel"):
        if m in sys.modules and getattr(sys.modules[m], "__file__", None):
            continue
        try:
            importlib.import_module(m)
        except ImportError:
            return False
    return True


def _install():
    sys.modules["pydicom"], sys.modules["nibabel"] = pydicom_stub, nibabel_stub
    sys.modules["nibabel"].aff2axcodes = g.axcodes


def _remove():
    for m in ("pydicom", "nibabel"):
        sys.modules.pop(m, None)


def _case(n=40, **kw):
    d = tempfile.mkdtemp()
    headers, arrays = make_series(n=n, **kw)
    for i, (h, a) in enumerate(zip(headers, arrays)):
        hdr = dict(vars(h), SOPClassUID="1.2.840.10008.5.1.4.1.1.2", StudyDate="20261020",
                   SeriesDescription="Abdomen Non-Contrast", InstanceNumber=i)
        pydicom_stub.write_fake(os.path.join(d, f"IM{i:04d}.dcm"), hdr, a)
    return d, headers


def _run(dicom_dir, out):
    from surgitwin_ct.pipeline import process_study
    return process_study(dicom_dir, out, "ST-P001", "S1")


def test_flow_end_to_end_with_stubs():
    if _have_real():
        return
    _install()
    try:
        d, _ = _case()
        out = tempfile.mkdtemp()
        res = _run(d, out)
        assert res["status"] == "processed", res
        proc = os.path.join(out, "processed")
        for f in ("ct_volume.nii.gz", "ct_metadata.json", "ct_volume_windowed.nii.gz", "processing_report.json"):
            assert os.path.exists(os.path.join(proc, f)), f
        # independent re-read of the written bytes + Member 2's contract header check
        from tools.check_nifti_header import check, read
        n, problems, _ = check(os.path.join(proc, "ct_volume.nii.gz"))
        assert problems == [], problems
        data = n["data"]
        w = g.voxel_to_world(n["sform"], np.argwhere(data > 500))
        assert np.allclose(w[w[:, 0] > 0].mean(axis=0), BLOBS[0][0], atol=1.5)      # not mirrored
        meta = json.load(open(os.path.join(proc, "ct_metadata.json")))
        assert meta["scan"]["date"] == "2026-10-20" and meta["scan"]["contrast_phase"] == "non_contrast"
        assert meta["preprocessing"]["windowed"] is False and meta["orientation_code"] == "RAS"
        assert "PatientName" not in json.dumps(meta)
        wn, _, _ = check(os.path.join(proc, "ct_volume_windowed.nii.gz"))    # windowed copy is separate float 0..1
        assert wn["data"].dtype.kind == "f" and wn["data"].max() <= 1.0
        # originals preserved byte-for-byte + read-only
        man = json.load(open(os.path.join(out, "original", "manifest.json")))
        src = {f: hashlib.sha256(open(os.path.join(d, f), "rb").read()).hexdigest() for f in os.listdir(d)}
        assert {k: v["sha256"] for k, v in man.items()} == src
        shutil.rmtree(d); shutil.rmtree(out)
    finally:
        _remove()


def test_flow_tilted_series_corrected():
    if _have_real():
        return
    _install()
    try:
        d, _ = _case(n=60, tilt_deg=15.0)
        out = tempfile.mkdtemp()
        res = _run(d, out)
        assert res["status"] == "processed", res
        meta = json.load(open(os.path.join(out, "processed", "ct_metadata.json")))
        assert meta["processing_notes"]["gantry_tilt_corrected"] is True and meta["preprocessing"]["resampled"] is True
    finally:
        _remove()


def test_flow_rejections():
    if _have_real():
        return
    _install()
    try:
        d, headers = _case()
        files = sorted(os.listdir(d))
        zs = sorted((float(pydicom_stub.dcmread(os.path.join(d, f), True).ImagePositionPatient[2]), f) for f in files)
        os.remove(os.path.join(d, zs[20][1]))                       # drop a middle slice
        out = tempfile.mkdtemp()
        res = _run(d, out)
        assert res["status"] == "validation_failed" and "missing slice" in res["message"], res
        assert not os.path.exists(os.path.join(out, "processed", "ct_volume.nii.gz"))
        # non-DICOM junk is reported, not fatal
        d2, _ = _case()
        open(os.path.join(d2, "notes.txt"), "w").write("hi")
        r2 = _run(d2, tempfile.mkdtemp())
        assert r2["status"] == "processed" and any(x["path"] == "notes.txt" for x in r2["invalid_files"])
        # empty folder
        r3 = _run(tempfile.mkdtemp(), tempfile.mkdtemp())
        assert r3["status"] == "validation_failed" and r3["error_code"] == "no_ct_series"
        # raw-looking data (rescale missing, values not HU) is caught by the HU plausibility gate
        d4 = tempfile.mkdtemp()
        hs, arrs = make_series()
        for i, (h, a) in enumerate(zip(hs, arrs)):
            hdr = dict(vars(h), SOPClassUID="x", RescaleSlope=1.0, RescaleIntercept=0.0)   # forgot -1024 => min 0
            pydicom_stub.write_fake(os.path.join(d4, f"{i}.dcm"), hdr, a)
        r4 = _run(d4, tempfile.mkdtemp())
        assert r4["status"] == "validation_failed" and r4["error_code"] == "hu_implausible", r4
    finally:
        _remove()
