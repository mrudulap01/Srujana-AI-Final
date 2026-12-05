"""QA failure-case tests confirming friendly errors and zero crashes on bad inputs."""

from __future__ import annotations

from pathlib import Path
import sys
import tempfile
import zipfile

import numpy as np
import pytest
import SimpleITK as sitk
from streamlit.testing.v1 import AppTest

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

import app as surgitwin_app
from core.io_loader import load_dicom_series, load_nifti
from core.segmentation import load_and_align_mask


def test_qa_wrong_file_type_and_empty_nifti() -> None:
    """Wrong file extension, garbage bytes, and empty 0-byte NIfTI fail cleanly without crashes."""
    with tempfile.TemporaryDirectory() as tmpdir:
        tmp = Path(tmpdir)
        bad_ext = tmp / "notes.txt"
        bad_ext.write_text("not a nifti", encoding="utf-8")
        with pytest.raises(ValueError, match="Expected .nii or .nii.gz"):
            load_nifti(bad_ext)

        empty_nii = tmp / "empty.nii.gz"
        empty_nii.write_bytes(b"")
        with pytest.raises(Exception):
            load_nifti(empty_nii)

        garbage_nii = tmp / "fake.nii.gz"
        garbage_nii.write_bytes(b"this is definitely not nifti content")
        with pytest.raises(Exception):
            load_nifti(garbage_nii)


def test_qa_corrupted_zip_empty_zip_and_single_dicom() -> None:
    """Corrupted zip, empty zip, non-DICOM zip, and single DICOM slice raise clear errors."""
    with tempfile.TemporaryDirectory() as tmpdir:
        tmp = Path(tmpdir)

        corrupt_zip = tmp / "corrupted.zip"
        corrupt_zip.write_bytes(b"PK\x03\x04corrupted-garbage-bytes")
        with pytest.raises(zipfile.BadZipFile):
            load_dicom_series(corrupt_zip)

        empty_zip = tmp / "empty.zip"
        with zipfile.ZipFile(empty_zip, "w"):
            pass
        with pytest.raises(FileNotFoundError, match="No valid DICOM series"):
            load_dicom_series(empty_zip)

        non_dcm_zip = tmp / "txt_only.zip"
        with zipfile.ZipFile(non_dcm_zip, "w") as zf:
            zf.writestr("hello.txt", "not dicom")
        with pytest.raises(FileNotFoundError, match="No valid DICOM series"):
            load_dicom_series(non_dcm_zip)

        # Single real DICOM slice from data/sample
        single_dir = tmp / "single_dcm"
        single_dir.mkdir()
        src_dcm = PROJECT_ROOT / "data" / "sample" / "c4kc_kits_00064_dicom" / "00000001.dcm"
        (single_dir / "00000001.dcm").write_bytes(src_dcm.read_bytes())
        with pytest.raises(ValueError, match="Only 1 slice"):
            load_dicom_series(single_dir)


def test_qa_empty_mask_and_wrong_shape_mask() -> None:
    """All-zero mask and completely mismatched mask fail with clear ValueError."""
    ct_vol = load_nifti(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz")
    with tempfile.TemporaryDirectory() as tmpdir:
        tmp = Path(tmpdir)
        zeros = np.zeros(ct_vol.shape_zyx, dtype=np.uint8)
        empty_img = sitk.GetImageFromArray(zeros)
        empty_img.SetSpacing(ct_vol.spacing)
        empty_img.SetOrigin(ct_vol.origin)
        empty_img.SetDirection(tuple(float(c) for c in ct_vol.direction.reshape(-1)))
        empty_mask_path = tmp / "empty_mask.nii.gz"
        sitk.WriteImage(empty_img, str(empty_mask_path))
        with pytest.raises(ValueError, match="empty"):
            load_and_align_mask(empty_mask_path, ct_vol)

        # Mask far outside CT physical extent (wrong shape & non-overlapping origin)
        far_arr = np.ones((10, 12, 12), dtype=np.uint8)
        far_img = sitk.GetImageFromArray(far_arr)
        far_img.SetSpacing((2.0, 2.0, 2.0))
        far_img.SetOrigin((9000.0, 9000.0, 9000.0))
        far_path = tmp / "wrong_shape_far.nii.gz"
        sitk.WriteImage(far_img, str(far_path))
        with pytest.raises(ValueError, match="zero overlapping foreground voxels"):
            load_and_align_mask(far_path, ct_vol)


def test_qa_ui_clear_sample_mask_and_bad_pipeline_graceful_error() -> None:
    """Verify UI handles bad mask in session gracefully and Clear sample mask switches to CT threshold mode."""
    at = AppTest.from_file(str(PROJECT_ROOT / "app.py"), default_timeout=60)
    at.run()
    assert not at.exception

    # Load sample case
    [b for b in at.button if "Load sample case" in b.label][0].click()
    at.run()
    assert not at.exception
    assert at.session_state["sample_mask_filename"] == "segmentation.nii.gz"

    # Inject corrupted mask bytes into sample_mask_bytes and click Generate -> must show st.error, no crash
    at.session_state["sample_mask_bytes"] = b"corrupted-nifti-bytes"
    [b for b in at.button if b.label == "Generate 3D Model"][0].click()
    at.run()
    assert not at.exception
    assert any("3D reconstruction failed" in e.value for e in at.error)

    # Click Clear sample mask -> falls back cleanly to CT isosurface mode
    [b for b in at.button if "Clear sample mask" in b.label][0].click()
    at.run()
    assert not at.exception
    assert "sample_mask_bytes" not in at.session_state
    [b for b in at.button if b.label == "Generate 3D Model"][0].click()
    at.run()
    assert not at.exception
    assert at.session_state["mesh_mode"] == "ct_isosurface"
