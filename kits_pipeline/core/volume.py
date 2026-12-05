"""Volume dataclass, spatial metadata representation, HU handling, and MPR slicing."""

from __future__ import annotations

from dataclasses import dataclass, field
import math
from typing import Any, Literal

import numpy as np
import SimpleITK as sitk

PlaneType = Literal["axial", "coronal", "sagittal"]


@dataclass(frozen=True)
class SliceView:
    """2D MPR slice extracted from a Volume with true physical aspect ratio."""

    image: np.ndarray
    aspect_ratio: float
    pixel_spacing_mm: tuple[float, float]
    physical_extent_mm: tuple[float, float]
    plane: str
    index: int
    axis_labels: tuple[str, str]


@dataclass
class Volume:
    """3D medical image volume with preserved metric spatial metadata.

    Attributes:
        array: 3D numpy array in ``(z, y, x)`` index order.
        spacing: Voxel spacing ``(sx, sy, sz)`` in millimetres (image X, Y, Z order).
        origin: Physical origin ``(ox, oy, oz)`` in millimetres (LPS world coordinates).
        direction: 3x3 direction cosines matrix (columns correspond to image X, Y, Z axes).
        modality: Imaging modality string (e.g. ``"CT"``).
        source_type: Source file format (e.g. ``"NIfTI"``, ``"DICOM"``).
        metadata: Additional clinical, header, and warning metadata.
    """

    array: np.ndarray
    spacing: tuple[float, float, float]
    origin: tuple[float, float, float]
    direction: np.ndarray
    modality: str = "Unknown"
    source_type: str = "Unknown"
    metadata: dict[str, Any] = field(default_factory=dict)

    def __post_init__(self) -> None:
        self.array = np.asarray(self.array)
        if self.array.ndim != 3:
            raise ValueError(f"Volume array must be 3D (z, y, x), got shape {self.array.shape}.")

        if len(self.spacing) != 3:
            raise ValueError(f"spacing must have 3 elements (x, y, z), got {self.spacing}.")
        self.spacing = tuple(float(s) for s in self.spacing)
        if any(not math.isfinite(s) or s <= 0.0 for s in self.spacing):
            raise ValueError(f"spacing values must be positive and finite, got {self.spacing}.")

        if len(self.origin) != 3:
            raise ValueError(f"origin must have 3 elements (x, y, z), got {self.origin}.")
        self.origin = tuple(float(o) for o in self.origin)
        if any(not math.isfinite(o) for o in self.origin):
            raise ValueError(f"origin values must be finite, got {self.origin}.")

        dir_arr = np.asarray(self.direction, dtype=np.float64)
        if dir_arr.size != 9:
            raise ValueError(f"direction must have 9 elements (3x3), got shape {dir_arr.shape}.")
        self.direction = dir_arr.reshape(3, 3)

    @property
    def shape_zyx(self) -> tuple[int, int, int]:
        """Return array shape as ``(nz, ny, nx)``."""
        return (int(self.array.shape[0]), int(self.array.shape[1]), int(self.array.shape[2]))

    @property
    def size_xyz(self) -> tuple[int, int, int]:
        """Return voxel counts as ``(nx, ny, nz)`` matching ``spacing`` order."""
        nz, ny, nx = self.shape_zyx
        return (nx, ny, nz)

    @property
    def physical_size_mm(self) -> tuple[float, float, float]:
        """Return physical extent ``(lx, ly, lz)`` in millimetres along image X, Y, Z axes."""
        nx, ny, nz = self.size_xyz
        sx, sy, sz = self.spacing
        return (nx * sx, ny * sy, nz * sz)

    @property
    def orientation_code(self) -> str:
        """Return 3-letter DICOM/ITK anatomical orientation code (e.g. LPS, IPL, RAS)."""
        return sitk.DICOMOrientImageFilter_GetOrientationFromDirectionCosines(
            self.direction.reshape(-1).tolist()
        )

    @property
    def warnings(self) -> list[str]:
        """Return any loading or spatial-integrity warnings attached to this volume."""
        return list(self.metadata.get("warnings", []))

    def voxel_to_physical(self, ijk_xyz: np.ndarray) -> np.ndarray:
        """Convert ``(N, 3)`` voxel indices in ``(x, y, z)`` order to LPS physical mm."""
        pts = np.asarray(ijk_xyz, dtype=np.float64)
        scaled = pts * np.asarray(self.spacing, dtype=np.float64)
        return np.asarray(self.origin, dtype=np.float64) + scaled @ self.direction.T

    def summary(self) -> dict[str, Any]:
        """Return volume dimensions, spacing, physical size in mm, orientation, and HU stats."""
        arr = self.array
        px, py, pz = self.physical_size_mm
        sx, sy, sz = self.spacing
        ox, oy, oz = self.origin
        return {
            "dimensions_zyx": self.shape_zyx,
            "dimensions_xyz": self.size_xyz,
            "spacing_mm": (round(sx, 6), round(sy, 6), round(sz, 6)),
            "physical_size_mm": (round(px, 2), round(py, 2), round(pz, 2)),
            "origin_mm": (round(ox, 3), round(oy, 3), round(oz, 3)),
            "orientation_code": self.orientation_code,
            "hu_min": round(float(np.nanmin(arr)), 2),
            "hu_max": round(float(np.nanmax(arr)), 2),
            "hu_mean": round(float(np.nanmean(arr)), 2),
            "modality": self.modality,
            "source_type": self.source_type,
            "warnings": self.warnings,
        }

    def _world_to_image_axes(self) -> tuple[int, int, int]:
        """Map anatomical LPS axes (world X=L, Y=P, Z=S) to distinct image axes (0=X,1=Y,2=Z)."""
        abs_dir = np.abs(self.direction)
        # Pick the dominant distinct image axis for each world axis via brute-force 3! check
        best_perm = (0, 1, 2)
        best_score = -1.0
        for ix in range(3):
            for iy in range(3):
                if iy == ix:
                    continue
                iz = 3 - ix - iy
                score = abs_dir[0, ix] + abs_dir[1, iy] + abs_dir[2, iz]
                if score > best_score:
                    best_score = score
                    best_perm = (ix, iy, iz)
        return best_perm

    def get_slice_count(self, plane: PlaneType) -> int:
        """Return the number of slices available along ``plane``."""
        ix, iy, iz = self._world_to_image_axes()
        # image axis j corresponds to numpy array axis (2 - j)
        plane_to_img = {"sagittal": ix, "coronal": iy, "axial": iz}
        if plane not in plane_to_img:
            raise ValueError(f"Unsupported plane '{plane}'. Expected axial, coronal, or sagittal.")
        np_axis = 2 - plane_to_img[plane]
        return int(self.array.shape[np_axis])

    def get_slice(self, plane: PlaneType, index: int) -> SliceView:
        """Extract a 2D slice for ``axial``, ``coronal``, or ``sagittal`` with physical aspect ratio.

        Uses ``direction`` cosines so anatomical planes are correctly identified even when a
        NIfTI volume is stored in non-LPS axis order (e.g., IPL).
        """
        ix, iy, iz = self._world_to_image_axes()
        # (slice_img_axis, row_img_axis, col_img_axis, axis_labels)
        plane_specs: dict[str, tuple[int, int, int, tuple[str, str]]] = {
            "axial": (iz, iy, ix, ("Right -> Left (mm)", "Anterior -> Posterior (mm)")),
            "coronal": (iy, iz, ix, ("Right -> Left (mm)", "Inferior -> Superior (mm)")),
            "sagittal": (ix, iz, iy, ("Anterior -> Posterior (mm)", "Inferior -> Superior (mm)")),
        }
        if plane not in plane_specs:
            raise ValueError(f"Unsupported plane '{plane}'. Expected axial, coronal, or sagittal.")

        slice_img_ax, row_img_ax, col_img_ax, axis_labels = plane_specs[plane]
        slice_np_ax = 2 - slice_img_ax
        n_slices = self.array.shape[slice_np_ax]
        if not (0 <= index < n_slices):
            raise IndexError(f"{plane} slice index {index} out of bounds [0, {n_slices - 1}].")

        raw_slice = np.take(self.array, index, axis=slice_np_ax)
        # Remaining numpy axes after np.take are sorted ascending from {0, 1, 2} \ {slice_np_ax}
        remaining_np_axes = [ax for ax in (0, 1, 2) if ax != slice_np_ax]
        row_np_ax = 2 - row_img_ax
        col_np_ax = 2 - col_img_ax
        if remaining_np_axes[0] != row_np_ax:
            raw_slice = raw_slice.T

        # Orient rows consistently: Superior up for coronal/sagittal; Anterior up for axial
        if plane in ("coronal", "sagittal"):
            if self.direction[2, row_img_ax] > 0:
                raw_slice = raw_slice[::-1, :]
        elif plane == "axial":
            if self.direction[1, row_img_ax] < 0:
                raw_slice = raw_slice[::-1, :]

        # Orient cols consistently: Left on right (+X) for axial/coronal; Posterior on right (+Y) for sagittal
        col_world_ax = 0 if plane in ("axial", "coronal") else 1
        if self.direction[col_world_ax, col_img_ax] < 0:
            raw_slice = raw_slice[:, ::-1]

        row_spacing = self.spacing[row_img_ax]
        col_spacing = self.spacing[col_img_ax]
        aspect_ratio = float(row_spacing / col_spacing)
        n_rows, n_cols = raw_slice.shape
        extent_mm = (float(n_cols * col_spacing), float(n_rows * row_spacing))

        return SliceView(
            image=np.ascontiguousarray(raw_slice),
            aspect_ratio=aspect_ratio,
            pixel_spacing_mm=(float(row_spacing), float(col_spacing)),
            physical_extent_mm=extent_mm,
            plane=plane,
            index=int(index),
            axis_labels=axis_labels,
        )


def window_hu(array: np.ndarray, level: float = 40.0, width: float = 400.0) -> np.ndarray:
    """Apply CT window/level (HU) and normalize intensities into ``[0.0, 1.0]``."""
    if width <= 0.0:
        raise ValueError(f"Window width must be positive, got {width}.")
    low = level - width / 2.0
    high = level + width / 2.0
    clipped = np.clip(np.asarray(array, dtype=np.float32), low, high)
    return (clipped - low) / (high - low)


def downsample_for_visualization(volume: Volume, max_dim: int = 256) -> Volume:
    """Return a strided downsampled copy of ``volume`` for visualization ONLY.

    Never use the returned volume for exported surface meshes; it updates ``spacing``
    to match the stride while preserving ``origin`` and ``direction``.
    """
    if max_dim < 16:
        raise ValueError(f"max_dim must be >= 16, got {max_dim}.")

    nz, ny, nx = volume.shape_zyx
    if max(nz, ny, nx) <= max_dim:
        meta = dict(volume.metadata)
        meta["visualization_only"] = True
        meta["downsampled"] = False
        return Volume(
            array=volume.array,
            spacing=volume.spacing,
            origin=volume.origin,
            direction=volume.direction.copy(),
            modality=volume.modality,
            source_type=volume.source_type,
            metadata=meta,
        )

    step_z = max(1, math.ceil(nz / max_dim))
    step_y = max(1, math.ceil(ny / max_dim))
    step_x = max(1, math.ceil(nx / max_dim))
    sub = np.ascontiguousarray(volume.array[::step_z, ::step_y, ::step_x])

    sx, sy, sz = volume.spacing
    new_spacing = (sx * step_x, sy * step_y, sz * step_z)
    meta = dict(volume.metadata)
    meta["visualization_only"] = True
    meta["downsampled"] = True
    meta["downsample_factors_zyx"] = (step_z, step_y, step_x)

    return Volume(
        array=sub,
        spacing=new_spacing,
        origin=volume.origin,
        direction=volume.direction.copy(),
        modality=volume.modality,
        source_type=volume.source_type,
        metadata=meta,
    )
