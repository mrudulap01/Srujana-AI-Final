"""Real-file pipeline test: DICOM on disk -> NIfTI + metadata. Needs pydicom + nibabel (skipped otherwise)."""
import hashlib
import json
import os

import numpy as np
import pytest

pytest.importorskip("pydicom")
nib = pytest.importorskip("nibabel")

from surgitwin_ct import export as exp  # noqa: E402
from surgitwin_ct.pipeline import process_study  # noqa: E402
from tests.dicom_factory import write_series  # noqa: E402
from tests.test_series_assembly import BLOBS, make_series  # noqa: E402


@pytest.fixture
def dicom_dir(tmp_path):
    h, a = make_series()
    d = tmp_path / "dicom"
    write_series(str(d), h, a)
    return d


def test_end_to_end_contract_compliance_and_no_mirroring(dicom_dir, tmp_path):
    res = process_study(str(dicom_dir), str(tmp_path / "STUDY-T1"), "ST-P001", "STUDY-T1")
    assert res["status"] == "processed", res
    proc = tmp_path / "STUDY-T1" / "processed"
    problems, _ = exp.validate_delivery(str(proc))
    assert problems == []
    img = nib.load(str(proc / "ct_volume.nii.gz"))
    assert nib.aff2axcodes(img.affine) == ("R", "A", "S")
    assert int(img.header["sform_code"]) == 1 and int(img.header["qform_code"]) == 1
    data = np.asanyarray(img.dataobj)
    idx = np.argwhere(data > 500)
    w = nib.affines.apply_affine(img.affine, idx)
    right = w[w[:, 0] > 0].mean(axis=0)
    assert np.allclose(right, BLOBS[0][0], atol=1.5)       # big blob on patient RIGHT (+x)
    meta = json.load(open(proc / "ct_metadata.json"))
    assert meta["scan"]["date"] == "2026-10-20" and meta["scan"]["contrast_phase"] == "non_contrast"
    assert "PatientName" not in json.dumps(meta)            # no PHI in metadata
    assert (proc / "ct_volume_windowed.nii.gz").exists()    # windowed copy is a SEPARATE file
    assert meta["preprocessing"]["windowed"] is False       # primary never windowed


def test_original_files_preserved_with_checksums(dicom_dir, tmp_path):
    before = {f: hashlib.sha256(open(dicom_dir / f, "rb").read()).hexdigest() for f in os.listdir(dicom_dir)}
    process_study(str(dicom_dir), str(tmp_path / "S"), "ST-P001", "S")
    man = json.load(open(tmp_path / "S" / "original" / "manifest.json"))
    assert {k: v["sha256"] for k, v in man.items()} == before
    if getattr(os, "geteuid", lambda: 1)() != 0:
        assert all(not os.access(tmp_path / "S" / "original" / k, os.W_OK) for k in before)


def test_missing_slice_rejected_with_clear_status(dicom_dir, tmp_path):
    files = sorted(os.listdir(dicom_dir))
    # delete a MIDDLE slice by position, not by name (file order is shuffled)
    import pydicom
    zs = sorted((float(pydicom.dcmread(dicom_dir / f, stop_before_pixels=True).ImagePositionPatient[2]), f) for f in files)
    os.remove(dicom_dir / zs[20][1])
    res = process_study(str(dicom_dir), str(tmp_path / "S"), "ST-P001", "S")
    assert res["status"] == "validation_failed" and "missing slice" in res["message"]
    assert not (tmp_path / "S" / "processed" / "ct_volume.nii.gz").exists()


def test_non_dicom_files_reported_not_fatal(dicom_dir, tmp_path):
    (dicom_dir / "notes.txt").write_text("hello")
    res = process_study(str(dicom_dir), str(tmp_path / "S"), "ST-P001", "S")
    assert res["status"] == "processed"
    assert any(f["path"] == "notes.txt" for f in res["invalid_files"])


def test_empty_folder_rejected(tmp_path):
    (tmp_path / "empty").mkdir()
    res = process_study(str(tmp_path / "empty"), str(tmp_path / "S"), "ST-P001", "S")
    assert res["status"] == "validation_failed" and res["error_code"] == "no_ct_series"
