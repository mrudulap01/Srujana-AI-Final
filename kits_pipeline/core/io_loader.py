"""NIfTI and DICOM series loading with preserved voxel spacing, origin, and orientation."""

from __future__ import annotations

import hashlib
import os
from pathlib import Path
import tempfile
from typing import Any
import warnings
import zipfile

import nibabel as nib
import numpy as np
import pydicom
import SimpleITK as sitk

from core.volume import Volume


def _emit_warning(msg: str, warning_list: list[str]) -> None:
    """Record a warning in metadata and emit a standard Python UserWarning."""
    warning_list.append(msg)
    warnings.warn(msg, UserWarning, stacklevel=2)


def _anonymize_patient_id(raw_pid: str) -> str:
    """Return a deterministic anonymized PatientID token."""
    cleaned = raw_pid.strip()
    if not cleaned:
        return "ANON-UNKNOWN"
    digest = hashlib.sha256(cleaned.encode("utf-8")).hexdigest()[:8].upper()
    return f"ANON-{digest}"


def load_nifti(path: str | Path) -> Volume:
    """Load a 3D NIfTI (.nii or .nii.gz) volume via SimpleITK, preserving spatial metadata."""
    nifti_path = Path(path)
    if not nifti_path.is_file():
        raise FileNotFoundError(f"NIfTI file not found: {nifti_path}")

    lower_name = nifti_path.name.lower()
    if not (lower_name.endswith(".nii") or lower_name.endswith(".nii.gz")):
        raise ValueError(f"Expected .nii or .nii.gz file, got: {nifti_path.name}")

    img = sitk.ReadImage(str(nifti_path))
    if img.GetDimension() != 3:
        raise ValueError(
            f"Expected a 3D NIfTI volume, got {img.GetDimension()}D image with size {img.GetSize()}."
        )

    array = sitk.GetArrayFromImage(img).astype(np.float32, copy=False)
    spacing = tuple(float(s) for s in img.GetSpacing())
    origin = tuple(float(o) for o in img.GetOrigin())
    direction = np.asarray(img.GetDirection(), dtype=np.float64).reshape(3, 3)

    warn_list: list[str] = []
    if min(array.shape) < 2:
        _emit_warning(
            f"NIfTI volume has a singleton dimension {array.shape}; a single 2D slice cannot form a true 3D volume.",
            warn_list,
        )
    vmin = float(np.nanmin(array))
    vmax = float(np.nanmax(array))
    looks_non_hu = vmin >= 0.0 and vmax <= 255.0
    if looks_non_hu:
        _emit_warning(
            f"NIfTI intensity range [{vmin:.2f}, {vmax:.2f}] lies within [0, 255]; "
            "values may NOT be in Hounsfield Units (HU) (e.g., mask, uint8, or normalized data).",
            warn_list,
        )

    nib_hdr = nib.load(str(nifti_path)).header
    descrip_raw = nib_hdr.get("descrip", b"").tobytes() if hasattr(nib_hdr.get("descrip", b""), "tobytes") else nib_hdr.get("descrip", "")
    if isinstance(descrip_raw, bytes):
        descrip = descrip_raw.split(b"\x00", 1)[0].decode("utf-8", errors="replace").strip()
    else:
        descrip = str(descrip_raw).strip()

    metadata: dict[str, Any] = {
        "filename": nifti_path.name,
        "filepath": str(nifti_path),
        "nifti_descrip": descrip,
        "nifti_dtype": str(nib_hdr.get_data_dtype()),
        "qform_code": int(nib_hdr["qform_code"]),
        "sform_code": int(nib_hdr["sform_code"]),
        "hu_plausible": not looks_non_hu,
        "warnings": warn_list,
    }

    modality = "CT" if not looks_non_hu else "Unknown"
    return Volume(
        array=array,
        spacing=spacing,
        origin=origin,
        direction=direction,
        modality=modality,
        source_type="NIfTI",
        metadata=metadata,
    )


def _discover_dicom_series(root_dir: Path) -> list[dict[str, Any]]:
    """Find all GDCM DICOM series across ``root_dir`` and its subdirectories."""
    discovered: list[dict[str, Any]] = []
    seen_pairs: set[tuple[str, str]] = set()

    for dirpath, _, _ in os.walk(root_dir):
        series_ids = sitk.ImageSeriesReader.GetGDCMSeriesIDs(dirpath)
        for sid in series_ids:
            if (dirpath, sid) in seen_pairs:
                continue
            seen_pairs.add((dirpath, sid))
            fnames = list(sitk.ImageSeriesReader.GetGDCMSeriesFileNames(dirpath, sid))
            if not fnames:
                continue
            series_desc = ""
            modality = ""
            try:
                ds = pydicom.dcmread(fnames[0], stop_before_pixels=True)
                series_desc = str(getattr(ds, "SeriesDescription", ""))
                modality = str(getattr(ds, "Modality", ""))
            except Exception:
                pass
            discovered.append(
                {
                    "series_uid": sid,
                    "directory": dirpath,
                    "num_slices": len(fnames),
                    "series_description": series_desc,
                    "modality": modality,
                    "file_names": fnames,
                }
            )
    return discovered


def _validate_dicom_geometry(
    file_names: list[str],
    warn_list: list[str],
) -> tuple[list[pydicom.Dataset], dict[str, Any]]:
    """Inspect ordered DICOM slice headers for spacing uniformity, gantry tilt, and rescale tags."""
    if len(file_names) < 2:
        raise ValueError(
            f"Only {len(file_names)} slice(s) in selected DICOM series; "
            "cannot form a 3D volume without verified multi-slice ordering and spacing."
        )

    headers = [pydicom.dcmread(f, stop_before_pixels=True) for f in file_names]

    positions: list[np.ndarray] = []
    orientations: list[np.ndarray] = []
    for ds in headers:
        ipp = getattr(ds, "ImagePositionPatient", None)
        iop = getattr(ds, "ImageOrientationPatient", None)
        ps = getattr(ds, "PixelSpacing", None)
        if ipp is None or iop is None or ps is None:
            raise ValueError(
                "DICOM slices lack required spatial tags (ImagePositionPatient, "
                "ImageOrientationPatient, or PixelSpacing); refusing to build an uncalibrated 3D volume."
            )
        positions.append(np.asarray([float(v) for v in ipp], dtype=np.float64))
        orientations.append(np.asarray([float(v) for v in iop], dtype=np.float64))

    row_cos = orientations[0][:3]
    col_cos = orientations[0][3:]
    normal = np.cross(row_cos, col_cos)
    norm_len = float(np.linalg.norm(normal))
    if norm_len < 1e-6:
        raise ValueError("Invalid ImageOrientationPatient cosines; slice normal is zero.")
    normal = normal / norm_len

    # Check if ImageOrientationPatient changes significantly across slices
    max_iop_diff = max(float(np.max(np.abs(o - orientations[0]))) for o in orientations)
    if max_iop_diff > 1e-3:
        _emit_warning(
            f"Inconsistent ImageOrientationPatient across slices (max delta {max_iop_diff:.4f}); "
            "volume orientation may be non-planar.",
            warn_list,
        )

    pos_arr = np.vstack(positions)
    projections = pos_arr @ normal
    diffs = np.diff(projections)
    abs_diffs = np.abs(diffs)
    median_step = float(np.median(abs_diffs))
    min_step = float(np.min(abs_diffs))
    max_step = float(np.max(abs_diffs))
    max_dev = float(np.max(np.abs(abs_diffs - median_step)))

    if min_step <= 1e-4:
        _emit_warning(
            f"Duplicate or zero slice spacing detected (min step {min_step:.6f} mm); "
            "volume NOT resampled.",
            warn_list,
        )
    elif max_dev > max(0.05, 0.02 * median_step):
        _emit_warning(
            f"Non-uniform slice spacing detected (min={min_step:.4f} mm, max={max_step:.4f} mm, "
            f"median={median_step:.4f} mm); volume NOT resampled.",
            warn_list,
        )

    # Check gantry tilt from both DICOM tag and inter-slice lateral shift (shear)
    raw_tilt = getattr(headers[0], "GantryDetectorTilt", None)
    tilt_deg = float(raw_tilt) if raw_tilt is not None else 0.0
    delta_vecs = np.diff(pos_arr, axis=0)
    in_plane_shifts = delta_vecs - np.outer(diffs, normal)
    max_shear = float(np.max(np.linalg.norm(in_plane_shifts, axis=1)))
    if abs(tilt_deg) > 0.1 or (median_step > 1e-4 and max_shear > 0.05 * median_step):
        _emit_warning(
            f"Gantry tilt or sheared slice stack detected (GantryDetectorTilt={tilt_deg:.2f} deg, "
            f"max lateral shift={max_shear:.4f} mm); volume NOT resampled.",
            warn_list,
        )

    has_rescale = any(
        hasattr(ds, "RescaleSlope") or hasattr(ds, "RescaleIntercept") for ds in headers
    )
    if not has_rescale:
        _emit_warning(
            "RescaleSlope/RescaleIntercept tags missing; pixel intensities may not be calibrated HU.",
            warn_list,
        )

    geom_stats = {
        "slice_spacing_min_mm": round(min_step, 6),
        "slice_spacing_max_mm": round(max_step, 6),
        "slice_spacing_median_mm": round(median_step, 6),
        "gantry_tilt_deg": round(tilt_deg, 3),
        "max_lateral_shift_mm": round(max_shear, 6),
    }
    return headers, geom_stats


def _safe_extract_zip(zip_path: Path, dest_dir: Path) -> None:
    """Extract a zip archive into ``dest_dir`` while preventing path-traversal writes."""
    dest_resolved = dest_dir.resolve()
    with zipfile.ZipFile(zip_path, "r") as zf:
        for member in zf.infolist():
            target = (dest_dir / member.filename).resolve()
            if not str(target).startswith(str(dest_resolved)):
                raise ValueError(f"Unsafe zip entry path detected: {member.filename}")
        zf.extractall(dest_dir)


def _load_dicom_from_dir(root_dir: Path, anonymize_patient_id: bool) -> Volume:
    """Load the largest GDCM-ordered DICOM series found under ``root_dir``."""
    series_list = _discover_dicom_series(root_dir)
    if not series_list:
        raise FileNotFoundError(f"No valid DICOM series found in: {root_dir}")

    # Pick the series with the most slices (deterministic tie-break by UID)
    series_list.sort(key=lambda s: (-s["num_slices"], s["series_uid"]))
    chosen = series_list[0]

    warn_list: list[str] = []
    if len(series_list) > 1:
        summary_str = "; ".join(
            f"{s['series_uid']} ({s['num_slices']} slices, '{s['series_description']}')"
            for s in series_list
        )
        _emit_warning(
            f"Multiple DICOM series detected ({len(series_list)}): [{summary_str}]. "
            f"Selected series {chosen['series_uid']} ({chosen['num_slices']} slices).",
            warn_list,
        )

    file_names: list[str] = chosen["file_names"]
    headers, geom_stats = _validate_dicom_geometry(file_names, warn_list)

    # Read ordered series with SimpleITK/GDCM as float32 so RescaleSlope/Intercept map cleanly to HU
    reader = sitk.ImageSeriesReader()
    reader.SetFileNames(file_names)
    reader.SetOutputPixelType(sitk.sitkFloat32)
    img = reader.Execute()

    array = sitk.GetArrayFromImage(img).astype(np.float32, copy=False)
    spacing = tuple(float(s) for s in img.GetSpacing())
    origin = tuple(float(o) for o in img.GetOrigin())
    direction = np.asarray(img.GetDirection(), dtype=np.float64).reshape(3, 3)

    ds0 = headers[0]
    raw_pid = str(getattr(ds0, "PatientID", ""))
    patient_id = _anonymize_patient_id(raw_pid) if anonymize_patient_id else raw_pid
    modality = str(getattr(ds0, "Modality", "Unknown")).strip() or "Unknown"

    kvp_val = getattr(ds0, "KVP", None)
    thickness_val = getattr(ds0, "SliceThickness", None)
    pixel_spacing_val = getattr(ds0, "PixelSpacing", None)

    available_series_info = [
        {
            "series_uid": s["series_uid"],
            "num_slices": s["num_slices"],
            "series_description": s["series_description"],
            "modality": s["modality"],
        }
        for s in series_list
    ]

    metadata: dict[str, Any] = {
        "PatientID": patient_id,
        "PatientID_anonymized": anonymize_patient_id,
        "Modality": modality,
        "StudyDescription": str(getattr(ds0, "StudyDescription", "")),
        "SeriesDescription": str(getattr(ds0, "SeriesDescription", "")),
        "Manufacturer": str(getattr(ds0, "Manufacturer", "")),
        "KVP": float(kvp_val) if kvp_val is not None else None,
        "SliceThickness": float(thickness_val) if thickness_val is not None else None,
        "PixelSpacing": [float(v) for v in pixel_spacing_val] if pixel_spacing_val is not None else None,
        "RescaleSlope": float(getattr(ds0, "RescaleSlope", 1.0)),
        "RescaleIntercept": float(getattr(ds0, "RescaleIntercept", 0.0)),
        "num_slices": len(file_names),
        "rows": int(getattr(ds0, "Rows", array.shape[1])),
        "columns": int(getattr(ds0, "Columns", array.shape[2])),
        "SeriesInstanceUID": chosen["series_uid"],
        "available_series": available_series_info,
        "selected_series_uid": chosen["series_uid"],
        "slice_spacing_stats_mm": geom_stats,
        "warnings": warn_list,
    }

    return Volume(
        array=array,
        spacing=spacing,
        origin=origin,
        direction=direction,
        modality=modality,
        source_type="DICOM",
        metadata=metadata,
    )


def load_dicom_series(
    folder_or_zip: str | Path,
    anonymize_patient_id: bool = True,
) -> Volume:
    """Load a DICOM series from a folder or .zip archive, ordered by ImagePositionPatient.

    Applies RescaleSlope/RescaleIntercept via SimpleITK/GDCM into Hounsfield Units,
    warns on non-uniform slice spacing or gantry tilt without resampling, and picks the
    series with the most slices when multiple series exist.
    """
    src = Path(folder_or_zip)
    if not src.exists():
        raise FileNotFoundError(f"DICOM source not found: {src}")

    if src.is_file():
        if src.suffix.lower() != ".zip":
            raise ValueError(f"Expected a directory or .zip file for DICOM loading, got: {src}")
        with tempfile.TemporaryDirectory() as tmpdir:
            tmp_path = Path(tmpdir)
            _safe_extract_zip(src, tmp_path)
            return _load_dicom_from_dir(tmp_path, anonymize_patient_id=anonymize_patient_id)

    return _load_dicom_from_dir(src, anonymize_patient_id=anonymize_patient_id)
