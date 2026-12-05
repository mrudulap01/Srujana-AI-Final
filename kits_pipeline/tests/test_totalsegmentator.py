"""Tests for optional TotalSegmentator feature-flagging, subprocess runner, and Dice helper."""

from __future__ import annotations

from pathlib import Path
import sys
from unittest import mock

import numpy as np
import pytest
import SimpleITK as sitk
from streamlit.testing.v1 import AppTest

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from core.io_loader import load_nifti
from core.segmentation import (
    compute_dice_score,
    is_totalsegmentator_available,
    run_totalsegmentator,
)


def test_totalseg_not_installed_keeps_app_safe_and_toggle_disabled() -> None:
    """When TotalSegmentator is not installed, is_totalsegmentator_available() is False and UI disables toggle."""
    assert is_totalsegmentator_available() is False
    with pytest.raises(RuntimeError, match="requirements-ai.txt"):
        run_totalsegmentator(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz")

    at = AppTest.from_file(str(PROJECT_ROOT / "app.py"), default_timeout=20)
    at.run()
    assert not at.exception
    ts_chk = [c for c in at.checkbox if "TotalSegmentator" in c.label][0]
    assert ts_chk.disabled is True
    assert any("requirements-ai.txt" in info.value for info in at.info)


def test_totalseg_toggle_enables_when_available_and_offline_error_is_clear(monkeypatch: pytest.MonkeyPatch) -> None:
    """Verify UI enables checkbox when importable and offline weight download fails with clear error."""
    monkeypatch.setattr("core.segmentation.is_totalsegmentator_available", lambda: True)
    monkeypatch.setattr("app.is_totalsegmentator_available", lambda: True)

    at = AppTest.from_file(str(PROJECT_ROOT / "app.py"), default_timeout=20)
    at.run()
    assert not at.exception
    ts_chk = [c for c in at.checkbox if "TotalSegmentator" in c.label][0]
    assert ts_chk.disabled is False

    # Simulate offline weight download failure inside subprocess
    fake_proc = mock.MagicMock()
    fake_proc.stdout = iter(["Downloading model for Task 297...\n", "requests.exceptions.ConnectionError: offline\n"])
    fake_proc.wait.return_value = 1

    with mock.patch("core.segmentation.subprocess.Popen", return_value=fake_proc):
        with pytest.raises(RuntimeError, match="totalseg_download_weights"):
            run_totalsegmentator(
                PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz",
                task="total",
                roi_subset=("kidney_left", "kidney_right"),
                fast=True,
                device="cpu",
            )


def test_totalseg_subprocess_pipeline_and_dice_calculation(monkeypatch: pytest.MonkeyPatch) -> None:
    """Verify Volume->temp NIfTI, CLI subprocess streaming, output label extraction, and Dice score."""
    monkeypatch.setattr("core.segmentation.is_totalsegmentator_available", lambda: True)

    ct_vol = load_nifti(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz")
    gt_img = sitk.ReadImage(str(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz"))
    gt_arr = sitk.GetArrayFromImage(gt_img)
    # Construct a synthetic TotalSegmentator-style output array (label 2=kidney_right, 3=kidney_left) from GT kidney=1
    gt_kidney = gt_arr == 1
    fake_ts_arr = np.where(gt_kidney, 2, 0).astype(np.uint8)

    streamed_logs: list[str] = []

    def fake_popen(cmd, stdout=None, stderr=None, text=None, env=None):
        assert "--fast" in cmd
        assert "--roi_subset" in cmd
        assert "kidney_left" in cmd and "kidney_right" in cmd
        out_path = Path(cmd[cmd.index("-o") + 1])
        out_img = sitk.GetImageFromArray(fake_ts_arr)
        out_img.CopyInformation(gt_img)
        sitk.WriteImage(out_img, str(out_path))

        proc = mock.MagicMock()
        proc.stdout = iter(["Predicting...\n", "Done!\n"])
        proc.wait.return_value = 0
        return proc

    with mock.patch("core.segmentation.subprocess.Popen", side_effect=fake_popen):
        seg_vol, label_map, notices = run_totalsegmentator(
            ct_vol,
            task="total",
            roi_subset=("kidney_left", "kidney_right"),
            fast=True,
            device="cpu",
            progress_callback=streamed_logs.append,
        )

    assert streamed_logs == ["Predicting...", "Done!"]
    assert label_map == {2: "kidney_right"}
    assert seg_vol.shape_zyx == ct_vol.shape_zyx
    assert compute_dice_score(seg_vol.array == 2, gt_kidney) == pytest.approx(1.0)
