"""Automated Streamlit AppTest and real-data UI rendering checks for app.py v1."""

from __future__ import annotations

from pathlib import Path
import sys
import zipfile

from streamlit.testing.v1 import AppTest

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

import app as surgitwin_app
from core.viewer import build_slice_figure


def test_app_initial_render() -> None:
    """Verify app.py boots cleanly, renders 4 tabs, and disables Generate button initially."""
    at = AppTest.from_file(str(PROJECT_ROOT / "app.py"), default_timeout=20)
    at.run()
    assert not at.exception
    assert len(at.tabs) == 4
    assert [t.label for t in at.tabs] == ["3D Model", "CT Viewer", "Metadata", "Simulator Link"]

    # Primary button should be disabled when no CT is loaded
    gen_btns = [b for b in at.button if b.label == "Generate 3D Model"]
    assert len(gen_btns) == 1
    assert gen_btns[0].disabled is True

    # TotalSegmentator checkbox should be disabled
    ts_checks = [c for c in at.checkbox if "TotalSegmentator" in c.label]
    assert len(ts_checks) == 1
    assert ts_checks[0].disabled is True


def test_app_with_real_nifti_and_dicom_session_state() -> None:
    """Verify CT Viewer and Metadata tabs render cleanly with real sample NIfTI and DICOM volumes."""
    nii_path = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz"
    vol_nii = surgitwin_app._cached_load_nifti_bytes(nii_path.read_bytes(), nii_path.name)

    at = AppTest.from_file(str(PROJECT_ROOT / "app.py"), default_timeout=20)
    at.session_state["volume"] = vol_nii
    at.session_state["loaded_source_key"] = ("nifti", nii_path.name, nii_path.stat().st_size)
    at.run()
    assert not at.exception

    gen_btns = [b for b in at.button if b.label == "Generate 3D Model"]
    assert gen_btns[0].disabled is False
    assert len(at.metric) == 4
    assert at.metric[0].value == "512 × 512 × 53"

    # Also test DICOM payload loader + Metadata table formatting
    dcm_dir = PROJECT_ROOT / "data" / "sample" / "c4kc_kits_00064_dicom"
    payload = tuple((p.name, p.read_bytes()) for p in sorted(dcm_dir.glob("*.dcm")))
    vol_dcm = surgitwin_app._cached_load_dicom_payload(payload)

    at_dcm = AppTest.from_file(str(PROJECT_ROOT / "app.py"), default_timeout=20)
    at_dcm.session_state["volume"] = vol_dcm
    at_dcm.session_state["loaded_source_key"] = ("dicom", ("test", len(payload)))
    at_dcm.run()
    assert not at_dcm.exception
    assert at_dcm.metric[0].value == "53 × 512 × 512"
    assert at_dcm.metric[3].value == "LPS"
    assert len(at_dcm.tabs[2].dataframe) == 2

    # Verify all 3 Plotly figures build cleanly from the real DICOM volume
    for plane in ("axial", "coronal", "sagittal"):
        sv = vol_dcm.get_slice(plane, vol_dcm.get_slice_count(plane) // 2)
        fig = build_slice_figure(sv, window_level=40.0, window_width=400.0)
        assert len(fig.data) == 1
        assert fig.layout.yaxis.scaleanchor == "x"
        assert fig.layout.yaxis.scaleratio == 1.0
