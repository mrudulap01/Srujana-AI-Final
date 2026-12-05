"""DICOM folder scanning, series selection, validation, original-file preservation, pixel loading.

Design: `validate_series` is a PURE function over header-like objects (anything with DICOM keyword
attributes), so it can be unit-tested without pydicom. Only scan_folder / load_pixels / preserve_originals
touch pydicom (imported lazily)."""
from __future__ import annotations

import hashlib
import json
import os
import shutil
import stat
from dataclasses import dataclass, field

import numpy as np

from . import geometry as geo

MIN_SLICES_FOR_3D = 20
MAX_REASONABLE_SLICE_MM = 5.0   # thicker slices are poor for small-stone work (warning, not failure)
SEVERE_TILT_DEG = 30.0


class DicomValidationError(Exception):
    def __init__(self, code: str, message: str, report=None):
        super().__init__(f"[{code}] {message}")
        self.code, self.message, self.report = code, message, report


def _f(h, name, default=None):
    v = getattr(h, name, None)
    return default if v is None or v == "" else v


def _floats(v):
    return [float(x) for x in v]


@dataclass
class SeriesReport:
    series_uid: str = ""
    n_files: int = 0
    rows: int = 0
    cols: int = 0
    pixel_spacing: tuple = ()
    iop: tuple = ()
    order: list = field(default_factory=list)          # indices into the input list, sorted along normal
    sorted_ipps: list = field(default_factory=list)
    slice_stats: dict = field(default_factory=dict)
    gantry_tilt_deg: float = 0.0
    slope: list = field(default_factory=list)          # per sorted slice
    intercept: list = field(default_factory=list)
    pad_value: object = None
    slice_thickness_mm: float | None = None
    contrast_phase: str = "unknown"
    problems: list = field(default_factory=list)       # blocking
    warnings: list = field(default_factory=list)
    ok: bool = False


def infer_contrast_phase(h) -> str:
    """Conservative: only claim non_contrast on explicit evidence. Excreted contrast looks like stone."""
    desc = (str(_f(h, "SeriesDescription", "")) + " " + str(_f(h, "ProtocolName", ""))).lower()
    if any(t in desc for t in ("non-contrast", "noncontrast", "non contrast", "plain", "native", "unenhanced", "w/o")):
        return "non_contrast"
    if any(t in desc for t in ("arterial", "angio")):
        return "arterial"
    if any(t in desc for t in ("nephro", "portal", "venous")):
        return "nephrographic"
    if any(t in desc for t in ("excret", "delayed", "urogram", "uro")):
        return "excretory"
    return "unknown"


def validate_series(headers: list, min_slices: int = MIN_SLICES_FOR_3D) -> SeriesReport:
    r = SeriesReport(n_files=len(headers))
    if not headers:
        r.problems.append("series has no files")
        return r
    h0 = headers[0]
    r.series_uid = str(_f(h0, "SeriesInstanceUID", ""))
    if str(_f(h0, "Modality", "")) != "CT":
        r.problems.append(f"Modality is {_f(h0, 'Modality', 'missing')!r}, expected 'CT'")
    if len(headers) < min_slices:
        r.problems.append(f"only {len(headers)} slices (< {min_slices}); not a usable 3D CT volume")

    # required tags on every slice
    required = ("ImagePositionPatient", "ImageOrientationPatient", "PixelSpacing", "Rows", "Columns")
    for i, h in enumerate(headers):
        miss = [t for t in required if _f(h, t) is None]
        if miss:
            r.problems.append(f"slice {i} missing required tags: {', '.join(miss)}")
            return r
    r.rows, r.cols = int(h0.Rows), int(h0.Columns)
    r.iop = tuple(_floats(h0.ImageOrientationPatient))
    r.pixel_spacing = tuple(_floats(h0.PixelSpacing))

    # consistency across slices
    for i, h in enumerate(headers):
        if (int(h.Rows), int(h.Columns)) != (r.rows, r.cols):
            r.problems.append(f"slice {i}: matrix {h.Rows}x{h.Columns} differs from {r.rows}x{r.cols}")
        if not np.allclose(_floats(h.ImageOrientationPatient), r.iop, atol=1e-3):
            r.problems.append(f"slice {i}: ImageOrientationPatient differs (mixed series?)")
        if not np.allclose(_floats(h.PixelSpacing), r.pixel_spacing, atol=1e-4):
            r.problems.append(f"slice {i}: PixelSpacing differs")
        if str(_f(h, "SeriesInstanceUID", "")) != r.series_uid:
            r.problems.append(f"slice {i}: different SeriesInstanceUID")
    if len({str(_f(h, "FrameOfReferenceUID", "")) for h in headers}) > 1:
        r.problems.append("multiple FrameOfReferenceUIDs in one series")
    if len({str(_f(h, "SOPInstanceUID", i)) for i, h in enumerate(headers)}) != len(headers):
        r.warnings.append("duplicate SOPInstanceUIDs (same file twice?)")
    if min(r.pixel_spacing) <= 0 or max(r.pixel_spacing) >= 10:
        r.problems.append(f"implausible PixelSpacing {r.pixel_spacing}")
    if r.problems:
        return r

    # geometry
    ipps = [_floats(h.ImagePositionPatient) for h in headers]
    try:
        order, dists = geo.sort_by_position(ipps, r.iop)
        r.order = [int(i) for i in order]
        r.sorted_ipps = [ipps[i] for i in r.order]
        r.slice_stats = geo.analyse_slice_positions(dists)
        r.gantry_tilt_deg = geo.gantry_tilt_deg(r.sorted_ipps, r.iop)
    except geo.GeometryError as e:
        r.problems.append(str(e))
        return r
    st = r.slice_stats
    if st["duplicate_positions"]:
        r.problems.append(f"duplicate slice positions at sorted indices {st['duplicate_positions']}")
    if st["gap_after_index"]:
        r.problems.append(f"missing slice(s): gap after sorted index {st['gap_after_index']} "
                          f"(spacing {st['spacing_mm']:.2f} mm)")
    if not st["duplicate_positions"] and not st["gap_after_index"] and not st["uniform"]:
        r.warnings.append(f"slice spacing non-uniform (max deviation {100 * st['max_relative_deviation']:.1f}%)")
    if r.gantry_tilt_deg > 0.5:
        r.warnings.append(f"gantry tilt {r.gantry_tilt_deg:.1f} deg - will be corrected by resampling")
    if r.gantry_tilt_deg > SEVERE_TILT_DEG:
        r.problems.append(f"gantry tilt {r.gantry_tilt_deg:.1f} deg is implausibly large")
    if st["spacing_mm"] > MAX_REASONABLE_SLICE_MM:
        r.warnings.append(f"slice spacing {st['spacing_mm']:.1f} mm is coarse for small-stone detection")
    r.slice_thickness_mm = float(_f(h0, "SliceThickness", st["spacing_mm"]))

    # rescale (per slice, in sorted order)
    miss_rescale = [i for i, h in enumerate(headers) if _f(h, "RescaleSlope") is None or _f(h, "RescaleIntercept") is None]
    if miss_rescale:
        r.warnings.append(f"{len(miss_rescale)} slice(s) lack RescaleSlope/Intercept; assuming 1/0 - verify HU")
    r.slope = [float(_f(headers[i], "RescaleSlope", 1.0)) for i in r.order]
    r.intercept = [float(_f(headers[i], "RescaleIntercept", 0.0)) for i in r.order]
    if any(s == 0 for s in r.slope):
        r.problems.append("RescaleSlope == 0")
    r.pad_value = _f(h0, "PixelPaddingValue")
    r.contrast_phase = infer_contrast_phase(h0)
    if r.contrast_phase == "unknown":
        r.warnings.append("contrast phase unknown - excreted contrast in the collecting system can mimic stones")
    if _f(h0, "PatientName") not in (None, "") or _f(h0, "PatientBirthDate") not in (None, ""):
        r.warnings.append("DICOM contains PatientName/BirthDate: dataset is not de-identified. "
                          "These fields are never copied into SurgiTwin metadata.")
    r.ok = not r.problems
    return r


# ------------------------------------------------------------------------------------------ file system
def _pydicom():
    try:
        import pydicom
        return pydicom
    except ImportError as e:  # pragma: no cover
        raise RuntimeError("pydicom is required: pip install pydicom") from e


def scan_folder(folder: str):
    """Walk folder; return ({series_uid: [(path, header), ...]}, [(path, reason)] for unreadable/non-DICOM)."""
    pyd = _pydicom()
    series, invalid = {}, []
    for root, _, files in os.walk(folder):
        for fn in sorted(files):
            p = os.path.join(root, fn)
            if fn.upper() == "DICOMDIR" or fn.startswith("."):
                continue
            try:
                ds = pyd.dcmread(p, stop_before_pixels=True)
            except Exception as e:
                invalid.append((p, f"not readable as DICOM: {type(e).__name__}"))
                continue
            if not hasattr(ds, "SeriesInstanceUID") or not hasattr(ds, "SOPClassUID"):
                invalid.append((p, "DICOM without SeriesInstanceUID/SOPClassUID"))
                continue
            series.setdefault(str(ds.SeriesInstanceUID), []).append((p, ds))
    return series, invalid


def _is_localizer(h) -> bool:
    it = [str(x).upper() for x in (_f(h, "ImageType", []) or [])]
    return "LOCALIZER" in it or "SCOUT" in str(_f(h, "SeriesDescription", "")).upper()


def select_series(series: dict, min_slices: int = MIN_SLICES_FOR_3D, series_uid: str | None = None):
    """Pick the CT series to process: explicit uid, else the largest non-localizer CT series.
    Returns (uid, [(path, header)])."""
    if series_uid:
        if series_uid not in series:
            raise DicomValidationError("series_not_found", f"SeriesInstanceUID {series_uid} not in dataset")
        return series_uid, series[series_uid]
    cands = {u: f for u, f in series.items()
             if str(_f(f[0][1], "Modality", "")) == "CT" and not _is_localizer(f[0][1]) and len(f) >= min_slices}
    if not cands:
        raise DicomValidationError("no_ct_series", f"no CT series with >= {min_slices} slices found "
                                                   f"({len(series)} series scanned)")
    uid = max(cands, key=lambda u: len(cands[u]))
    return uid, cands[uid]


def sha256_file(path: str, chunk: int = 1 << 20) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        while b := f.read(chunk):
            h.update(b)
    return h.hexdigest()


def preserve_originals(files: list, dest_dir: str) -> dict:
    """Copy original DICOM files untouched into dest_dir, record SHA-256, mark read-only.
    Skips files that already live in dest_dir. Returns the manifest (also written as manifest.json)."""
    os.makedirs(dest_dir, exist_ok=True)
    manifest = {}
    for path in files:
        target = os.path.join(dest_dir, os.path.basename(path))
        if os.path.abspath(path) != os.path.abspath(target):
            base, ext, n = os.path.splitext(target)[0], os.path.splitext(target)[1], 1
            while os.path.exists(target):
                target, n = f"{base}_{n}{ext}", n + 1
            shutil.copy2(path, target)
        os.chmod(target, stat.S_IRUSR | stat.S_IRGRP | stat.S_IROTH)
        manifest[os.path.basename(target)] = {"sha256": sha256_file(target), "bytes": os.path.getsize(target)}
    with open(os.path.join(dest_dir, "manifest.json"), "w") as f:
        json.dump(manifest, f, indent=2)
    return manifest


def load_stored_pixels(paths_sorted: list, rows: int, cols: int) -> np.ndarray:
    """Read pixel data in slice order -> stored-value array [i(col), j(row), k(slice)]. Never rescaled here."""
    pyd = _pydicom()
    out = None
    for k, p in enumerate(paths_sorted):
        ds = pyd.dcmread(p)
        try:
            arr = ds.pixel_array  # [row, col]
        except Exception as e:
            raise DicomValidationError(
                "pixel_decode_failed",
                f"cannot decode pixel data of {os.path.basename(p)} ({type(e).__name__}). Compressed transfer "
                f"syntax? install pylibjpeg/gdcm.") from e
        if arr.shape != (rows, cols):
            raise DicomValidationError("bad_matrix", f"{os.path.basename(p)} has shape {arr.shape}")
        if out is None:
            out = np.empty((cols, rows, len(paths_sorted)), dtype=arr.dtype)
        out[:, :, k] = arr.T
    return out
