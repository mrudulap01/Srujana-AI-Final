"""Real-data smoke test for NIfTI and DICOM loading in core.io_loader and core.volume."""

from __future__ import annotations

import json
from pathlib import Path
import sys
import tempfile
import zipfile

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from core.io_loader import load_dicom_series, load_nifti
from core.volume import downsample_for_visualization, window_hu


def main() -> None:
    nifti_path = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz"
    dicom_dir = PROJECT_ROOT / "data" / "sample" / "c4kc_kits_00064_dicom"

    print("=== 1. Real NIfTI Load (KiTS23 case_00064) ===")
    vol_nii = load_nifti(nifti_path)
    print(json.dumps(vol_nii.summary(), indent=2))
    for plane in ("axial", "coronal", "sagittal"):
        n_slices = vol_nii.get_slice_count(plane)
        sv = vol_nii.get_slice(plane, n_slices // 2)
        print(
            f"  NIfTI {plane}: count={n_slices}, slice_shape={sv.image.shape}, "
            f"aspect_ratio={sv.aspect_ratio:.4f}, pixel_spacing_mm={sv.pixel_spacing_mm}, "
            f"extent_mm={tuple(round(x, 2) for x in sv.physical_extent_mm)}"
        )

    print("\n=== 2. Real DICOM Folder Load (C4KC-KiTS KiTS-00064) ===")
    vol_dcm = load_dicom_series(dicom_dir)
    print(json.dumps(vol_dcm.summary(), indent=2))
    print("DICOM metadata (subset):", json.dumps(
        {
            k: vol_dcm.metadata[k]
            for k in (
                "PatientID",
                "Modality",
                "StudyDescription",
                "SeriesDescription",
                "Manufacturer",
                "KVP",
                "SliceThickness",
                "PixelSpacing",
                "num_slices",
                "rows",
                "columns",
                "slice_spacing_stats_mm",
            )
        },
        indent=2,
    ))
    for plane in ("axial", "coronal", "sagittal"):
        n_slices = vol_dcm.get_slice_count(plane)
        sv = vol_dcm.get_slice(plane, n_slices // 2)
        print(
            f"  DICOM {plane}: count={n_slices}, slice_shape={sv.image.shape}, "
            f"aspect_ratio={sv.aspect_ratio:.4f}, pixel_spacing_mm={sv.pixel_spacing_mm}, "
            f"extent_mm={tuple(round(x, 2) for x in sv.physical_extent_mm)}"
        )

    print("\n=== 3. Real DICOM Zip Load & Visualization Helpers ===")
    with tempfile.TemporaryDirectory() as tmpdir:
        zip_path = Path(tmpdir) / "c4kc_kits_00064_dicom.zip"
        with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_STORED) as zf:
            for item in sorted(dicom_dir.iterdir()):
                if item.is_file():
                    zf.write(item, arcname=item.name)
        vol_zip = load_dicom_series(zip_path)
        print("Zip-loaded dimensions_zyx:", vol_zip.shape_zyx, "HU min/max:", vol_zip.summary()["hu_min"], vol_zip.summary()["hu_max"])

    vis_vol = downsample_for_visualization(vol_dcm, max_dim=128)
    print("Downsampled vis summary:", json.dumps(vis_vol.summary(), indent=2))
    print("Downsampled metadata flags:", vis_vol.metadata.get("visualization_only"), vis_vol.metadata.get("downsample_factors_zyx"))
    win = window_hu(vol_dcm.get_slice("axial", 26).image, level=40.0, width=400.0)
    print(f"Windowed axial slice min={win.min():.3f}, max={win.max():.3f}")

    # Verify non-HU NIfTI warning on the real segmentation mask (labels 0..3)
    seg_path = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz"
    print("\n=== 4. Non-HU Warning Check on Real Mask File ===")
    seg_as_nii = load_nifti(seg_path)
    print("Warnings emitted:", seg_as_nii.warnings)


if __name__ == "__main__":
    main()
