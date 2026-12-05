"""Segmentation mask loading, validation/alignment, and optional TotalSegmentator integration."""

from __future__ import annotations

import importlib.util
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from typing import Any, Callable, Mapping, Sequence

import numpy as np
import SimpleITK as sitk

from core.meshing import KITS23_LABELS, TOTALSEGMENTATOR_LABELS
from core.volume import Volume

TOTALSEG_CPU_EXPECTED_RUNTIME = (
    "~1-3 minutes on a 4-core CPU with --fast (3 mm) and --roi_subset kidney_left kidney_right; "
    "full 1.5 mm `total` without --fast takes ~10-30+ minutes on CPU."
)


def is_totalsegmentator_available() -> bool:
    """Return True if both ``totalsegmentator`` and ``torch`` are importable."""
    return (
        importlib.util.find_spec("totalsegmentator") is not None
        and importlib.util.find_spec("torch") is not None
    )


def _volume_to_sitk(volume: Volume) -> sitk.Image:
    """Construct a SimpleITK reference Image preserving spacing, origin, and direction."""
    img = sitk.GetImageFromArray(volume.array)
    img.SetSpacing(tuple(float(s) for s in volume.spacing))
    img.SetOrigin(tuple(float(o) for o in volume.origin))
    img.SetDirection(tuple(float(c) for c in volume.direction.reshape(-1)))
    return img


def infer_label_names(
    mask_array: np.ndarray,
    preset: Mapping[int, str] | None = None,
) -> dict[int, str]:
    """Build a label-ID-to-name dictionary for non-zero integer labels present in ``mask_array``."""
    present = [int(v) for v in np.unique(np.rint(mask_array).astype(np.int32)) if int(v) > 0]
    if not present:
        return {}

    if preset is not None:
        return {lbl: preset.get(lbl, f"label_{lbl}") for lbl in present}

    if set(present).issubset(set(KITS23_LABELS.keys())):
        return {lbl: KITS23_LABELS[lbl] for lbl in present}
    if set(present).issubset(set(TOTALSEGMENTATOR_LABELS.keys())):
        return {lbl: TOTALSEGMENTATOR_LABELS.get(lbl, f"label_{lbl}") for lbl in present}
    return {lbl: f"label_{lbl}" for lbl in present}


def compute_dice_score(pred_mask: np.ndarray, gt_mask: np.ndarray) -> float:
    """Compute binary Dice similarity coefficient between two boolean masks."""
    pred = np.asarray(pred_mask, dtype=bool)
    gt = np.asarray(gt_mask, dtype=bool)
    if pred.shape != gt.shape:
        raise ValueError(f"Shape mismatch for Dice computation: {pred.shape} vs {gt.shape}.")
    denom = int(np.count_nonzero(pred) + np.count_nonzero(gt))
    if denom == 0:
        return 1.0
    inter = int(np.count_nonzero(pred & gt))
    return float(2.0 * inter / denom)


def load_and_align_mask(
    mask_path: str | Path,
    reference_volume: Volume,
    label_names: Mapping[int, str] | None = None,
    spacing_tol_mm: float = 1e-3,
    origin_tol_mm: float = 1e-2,
    direction_tol: float = 1e-3,
) -> tuple[Volume, list[str], dict[int, str]]:
    """Load a NIfTI segmentation mask and verify or align its spatial grid to ``reference_volume``.

    If shape, spacing, origin, or direction differ from ``reference_volume``, attempts
    nearest-neighbor resampling onto the CT grid via SimpleITK and returns clear notices.
    Raises ``ValueError`` if the mask is non-3D, non-integer, empty, or fails spatial alignment.
    """
    mpath = Path(mask_path)
    if not mpath.is_file():
        raise FileNotFoundError(f"Mask file not found: {mpath}")

    lower_name = mpath.name.lower()
    if not (lower_name.endswith(".nii") or lower_name.endswith(".nii.gz")):
        raise ValueError(f"Mask must be a .nii or .nii.gz file, got: {mpath.name}")

    mask_img = sitk.ReadImage(str(mpath))
    if mask_img.GetDimension() != 3:
        raise ValueError(
            f"Expected a 3D mask volume, got {mask_img.GetDimension()}D image ({mask_img.GetSize()})."
        )

    raw_arr = sitk.GetArrayFromImage(mask_img)
    if np.issubdtype(raw_arr.dtype, np.floating):
        max_frac = float(np.max(np.abs(raw_arr - np.rint(raw_arr))))
        if max_frac > 1e-3:
            raise ValueError(
                f"Mask contains continuous non-integer values (max fractional diff {max_frac:.4f}); "
                "please upload a discrete label map."
            )
    int_arr = np.rint(raw_arr).astype(np.int32)
    if not np.any(int_arr > 0):
        raise ValueError("Uploaded segmentation mask is empty (contains no non-zero labels).")

    m_spacing = tuple(float(s) for s in mask_img.GetSpacing())
    m_origin = tuple(float(o) for o in mask_img.GetOrigin())
    m_dir = np.asarray(mask_img.GetDirection(), dtype=np.float64).reshape(3, 3)

    shape_ok = tuple(int_arr.shape) == reference_volume.shape_zyx
    spacing_ok = bool(np.allclose(m_spacing, reference_volume.spacing, atol=spacing_tol_mm))
    origin_ok = bool(np.allclose(m_origin, reference_volume.origin, atol=origin_tol_mm))
    dir_ok = bool(np.allclose(m_dir, reference_volume.direction, atol=direction_tol))

    notices: list[str] = []
    if shape_ok and spacing_ok and origin_ok and dir_ok:
        final_arr = int_arr
        final_spacing = reference_volume.spacing
        final_origin = reference_volume.origin
        final_dir = reference_volume.direction.copy()
        notices.append(
            f"Mask '{mpath.name}' verified against CT grid: exact match "
            f"(shape={reference_volume.shape_zyx}, spacing={tuple(round(s, 4) for s in final_spacing)} mm)."
        )
    else:
        mismatch_reasons: list[str] = []
        if not shape_ok:
            mismatch_reasons.append(f"shape {tuple(int_arr.shape)} vs CT {reference_volume.shape_zyx}")
        if not spacing_ok:
            mismatch_reasons.append(
                f"spacing {tuple(round(s, 4) for s in m_spacing)} vs CT {tuple(round(s, 4) for s in reference_volume.spacing)}"
            )
        if not origin_ok:
            mismatch_reasons.append(
                f"origin {tuple(round(o, 2) for o in m_origin)} vs CT {tuple(round(o, 2) for o in reference_volume.origin)}"
            )
        if not dir_ok:
            mismatch_reasons.append("direction cosines differ from CT")

        ref_img = _volume_to_sitk(reference_volume)
        mask_int_img = sitk.GetImageFromArray(int_arr)
        mask_int_img.SetSpacing(m_spacing)
        mask_int_img.SetOrigin(m_origin)
        mask_int_img.SetDirection(tuple(float(c) for c in m_dir.reshape(-1)))

        resampled_img = sitk.Resample(
            mask_int_img,
            ref_img,
            sitk.Transform(),
            sitk.sitkNearestNeighbor,
            0,
            sitk.sitkInt32,
        )
        final_arr = sitk.GetArrayFromImage(resampled_img).astype(np.int32)
        if not np.any(final_arr > 0):
            raise ValueError(
                "Mask grid mismatch ("
                + "; ".join(mismatch_reasons)
                + "), and nearest-neighbor resampling onto the CT grid produced zero overlapping foreground voxels."
            )
        final_spacing = reference_volume.spacing
        final_origin = reference_volume.origin
        final_dir = reference_volume.direction.copy()
        notices.append(
            "Mask grid mismatch detected ("
            + "; ".join(mismatch_reasons)
            + "). Resampled mask onto CT grid using SimpleITK nearest-neighbor interpolation."
        )

    resolved_labels = infer_label_names(final_arr, preset=label_names)
    mask_vol = Volume(
        array=final_arr,
        spacing=final_spacing,
        origin=final_origin,
        direction=final_dir,
        modality="SEG",
        source_type="NIfTI-Mask",
        metadata={
            "filename": mpath.name,
            "labels": resolved_labels,
            "resampled_to_ct": not (shape_ok and spacing_ok and origin_ok and dir_ok),
            "warnings": notices if not (shape_ok and spacing_ok and origin_ok and dir_ok) else [],
        },
    )
    return mask_vol, notices, resolved_labels


def _resolve_totalseg_executable() -> list[str]:
    """Locate the TotalSegmentator CLI executable in the current Python environment."""
    scripts_dir = Path(sys.executable).resolve().parent
    for name in ("TotalSegmentator.exe", "TotalSegmentator"):
        candidate = scripts_dir / name
        if candidate.is_file():
            return [str(candidate)]
    found = shutil.which("TotalSegmentator")
    if found:
        return [found]
    return [sys.executable, "-m", "totalsegmentator.bin.TotalSegmentator"]


def _extract_totalseg_label_map(output_path: Path, output_array: np.ndarray) -> dict[int, str]:
    """Derive label ID -> class name map strictly from what TotalSegmentator actually output."""
    present_ids = [int(v) for v in np.unique(np.rint(output_array).astype(np.int32)) if int(v) > 0]
    if not present_ids:
        return {}

    ext_labels: dict[int, str] = {}
    try:
        from totalsegmentator.nifti_ext_header import load_multilabel_nifti  # type: ignore

        _, label_dict = load_multilabel_nifti(str(output_path))
        if isinstance(label_dict, dict):
            ext_labels = {int(k): str(v) for k, v in label_dict.items()}
    except Exception:
        ext_labels = {}

    if ext_labels:
        return {lbl: ext_labels.get(lbl, TOTALSEGMENTATOR_LABELS.get(lbl, f"label_{lbl}")) for lbl in present_ids}

    return {lbl: TOTALSEGMENTATOR_LABELS.get(lbl, f"label_{lbl}") for lbl in present_ids}


def run_totalsegmentator(
    volume_path_or_nifti: Volume | str | Path,
    task: str = "total",
    roi_subset: Sequence[str] | None = ("kidney_left", "kidney_right"),
    fast: bool = True,
    device: str = "cpu",
    progress_callback: Callable[[str], None] | None = None,
) -> tuple[Volume, dict[int, str], list[str]]:
    """Run optional pretrained TotalSegmentator inference via CLI subprocess.

    Note: TotalSegmentator segments anatomical structures (e.g. kidneys, cysts, organs)
    and does NOT segment kidney stones.

    Args:
        volume_path_or_nifti: Loaded ``Volume`` (e.g. from DICOM or NIfTI) or path to ``.nii``/``.nii.gz``.
        task: TotalSegmentator task name (default ``"total"``).
        roi_subset: Optional subset of structure names (default ``("kidney_left", "kidney_right")``).
        fast: Use lower-resolution 3 mm model (``--fast``) to keep CPU runtime manageable.
        device: Inference device (``"cpu"``, ``"gpu"``, ``"mps"``).
        progress_callback: Optional callback receiving streamed CLI output lines.
    """
    if not is_totalsegmentator_available():
        raise RuntimeError(
            "TotalSegmentator / PyTorch are not installed in this environment. "
            "Install optional AI dependencies via `pip install -r requirements-ai.txt`."
        )

    with tempfile.TemporaryDirectory() as tmpdir:
        tmp_path = Path(tmpdir)
        ref_vol: Volume | None = None

        if isinstance(volume_path_or_nifti, Volume):
            ref_vol = volume_path_or_nifti
            input_nifti = tmp_path / "input_ct.nii.gz"
            sitk.WriteImage(_volume_to_sitk(ref_vol), str(input_nifti))
        else:
            input_nifti = Path(volume_path_or_nifti)
            if not input_nifti.is_file():
                raise FileNotFoundError(f"Input NIfTI file not found: {input_nifti}")

        output_nifti = tmp_path / "totalseg_output.nii.gz"
        cmd = [
            *_resolve_totalseg_executable(),
            "-i",
            str(input_nifti),
            "-o",
            str(output_nifti),
            "--ml",
            "--task",
            task,
            "--device",
            device,
        ]
        if fast:
            cmd.append("--fast")
        if roi_subset:
            cmd.append("--roi_subset")
            cmd.extend(str(r) for r in roi_subset)

        env = os.environ.copy()
        env["PYTHONUNBUFFERED"] = "1"
        proc = subprocess.Popen(
            cmd,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            env=env,
        )

        collected_lines: list[str] = []
        assert proc.stdout is not None
        for line in proc.stdout:
            clean = line.rstrip()
            if clean:
                collected_lines.append(clean)
                if progress_callback is not None:
                    progress_callback(clean)
        returncode = proc.wait()

        if returncode != 0:
            tail = "\n".join(collected_lines[-15:])
            lower_log = tail.lower()
            if any(
                tok in lower_log
                for tok in (
                    "connectionerror",
                    "urlerror",
                    "httperror",
                    "maxretryerror",
                    "nameresolutionerror",
                    "failed to establish a new connection",
                    "sslerror",
                    "timed out",
                    "offline",
                )
            ):
                raise RuntimeError(
                    "TotalSegmentator could not download pretrained model weights (offline or network error). "
                    "On a machine with internet access, run `totalseg_download_weights -t "
                    f"{task}` and copy `~/.totalsegmentator` to this system.\nDetails:\n{tail}"
                )
            raise RuntimeError(f"TotalSegmentator failed (exit code {returncode}):\n{tail}")

        if not output_nifti.is_file():
            raise RuntimeError(
                "TotalSegmentator completed without writing an output segmentation NIfTI file."
            )

        raw_img = sitk.ReadImage(str(output_nifti))
        raw_arr = sitk.GetArrayFromImage(raw_img)
        actual_label_map = _extract_totalseg_label_map(output_nifti, raw_arr)

        if ref_vol is not None:
            aligned_vol, notices, final_labels = load_and_align_mask(
                output_nifti,
                reference_volume=ref_vol,
                label_names=actual_label_map,
            )
            return aligned_vol, final_labels, notices

        mask_vol = Volume(
            array=np.rint(raw_arr).astype(np.int32),
            spacing=tuple(float(s) for s in raw_img.GetSpacing()),
            origin=tuple(float(o) for o in raw_img.GetOrigin()),
            direction=np.asarray(raw_img.GetDirection(), dtype=np.float64).reshape(3, 3),
            modality="SEG",
            source_type="TotalSegmentator",
            metadata={"labels": actual_label_map, "task": task, "fast": fast},
        )
        return mask_vol, actual_label_map, [
            f"TotalSegmentator ({task}, fast={fast}) finished; found labels: {actual_label_map}."
        ]
