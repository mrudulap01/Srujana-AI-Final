"""Verification suite proving 3D meshes are genuinely derived from real/calibrated input data."""

from __future__ import annotations

import hashlib
import math
from pathlib import Path
import sys
import tempfile

import numpy as np
import pydicom
from pydicom.dataset import FileDataset, FileMetaDataset
from pydicom.uid import CTImageStorage, ExplicitVRLittleEndian, generate_uid
import pytest
import SimpleITK as sitk
import trimesh

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from core.export import export_mesh, export_scene
from core.io_loader import load_dicom_series, load_nifti
from core.meshing import KITS23_LABELS, mesh_from_ct_threshold, mesh_from_mask, meshes_from_labelmap
from core.segmentation import load_and_align_mask


def _write_synthetic_ct_slice(
    out_path: Path,
    pixel_array: np.ndarray,
    z_mm: float,
    study_uid: str,
    series_uid: str,
    instance_num: int,
    pixel_spacing: tuple[float, float] = (0.8, 0.8),
    slice_thickness: float = 2.0,
    slope: float = 2.0,
    intercept: float = -1000.0,
) -> None:
    """Create a valid synthetic CT DICOM slice on disk with pydicom."""
    file_meta = FileMetaDataset()
    file_meta.MediaStorageSOPClassUID = CTImageStorage
    file_meta.MediaStorageSOPInstanceUID = generate_uid()
    file_meta.TransferSyntaxUID = ExplicitVRLittleEndian
    file_meta.ImplementationClassUID = generate_uid()

    ds = FileDataset(str(out_path), {}, file_meta=file_meta, preamble=b"\0" * 128)
    ds.SOPClassUID = file_meta.MediaStorageSOPClassUID
    ds.SOPInstanceUID = file_meta.MediaStorageSOPInstanceUID
    ds.StudyInstanceUID = study_uid
    ds.SeriesInstanceUID = series_uid
    ds.FrameOfReferenceUID = generate_uid()
    ds.Modality = "CT"
    ds.PatientID = "SYNTH-VERIFY-01"
    ds.InstanceNumber = instance_num
    ds.Rows, ds.Columns = pixel_array.shape
    ds.SamplesPerPixel = 1
    ds.PhotometricInterpretation = "MONOCHROME2"
    ds.BitsAllocated = 16
    ds.BitsStored = 16
    ds.HighBit = 15
    ds.PixelRepresentation = 1
    ds.PixelSpacing = [float(pixel_spacing[0]), float(pixel_spacing[1])]
    ds.SliceThickness = float(slice_thickness)
    ds.ImageOrientationPatient = [1.0, 0.0, 0.0, 0.0, 1.0, 0.0]
    ds.ImagePositionPatient = [0.0, 0.0, float(z_mm)]
    ds.RescaleSlope = float(slope)
    ds.RescaleIntercept = float(intercept)
    ds.PixelData = np.asarray(pixel_array, dtype=np.int16).tobytes()
    pydicom.dcmwrite(str(out_path), ds, enforce_file_format=True)


def test_01_phantom_sphere_anisotropic_spacing() -> None:
    """1. PHANTOM SPHERE: r=20mm at spacing (0.7, 0.7, 2.5)mm -> analytic volume within 3% and ~40mm bbox."""
    sx, sy, sz = 0.7, 0.7, 2.5
    radius_mm = 20.0
    nz, ny, nx = 28, 80, 80
    zz, yy, xx = np.ogrid[:nz, :ny, :nx]
    cz, cy, cx = (nz - 1) / 2.0, (ny - 1) / 2.0, (nx - 1) / 2.0
    dist_mm = np.sqrt(((xx - cx) * sx) ** 2 + ((yy - cy) * sy) ** 2 + ((zz - cz) * sz) ** 2)
    mask = dist_mm <= radius_mm

    mesh, stats = mesh_from_mask(
        mask,
        spacing=(sx, sy, sz),
        origin=(0.0, 0.0, 0.0),
        direction=np.eye(3),
        smoothing_iters=8,
        decimate_ratio=0.0,
    )
    analytic_vol_mm3 = (4.0 / 3.0) * math.pi * (radius_mm ** 3)
    rel_err = abs(stats["volume_mm3"] - analytic_vol_mm3) / analytic_vol_mm3
    assert stats["is_watertight"] is True
    assert rel_err <= 0.03, f"Volume error {rel_err:.4f} exceeded 3%"
    for axis_len in stats["bbox_size_mm"]:
        assert 37.5 <= axis_len <= 42.5, f"Expected ~40mm extent, got {axis_len}"


def test_02_voxel_count_consistency_real_sample() -> None:
    """2. VOXEL-COUNT CONSISTENCY: real sample mask mesh volume matches voxel_count * voxel_vol within ~5%."""
    mask_vol = load_nifti(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz")
    meshes, stats = meshes_from_labelmap(
        mask_vol,
        label_names=KITS23_LABELS,
        smoothing_iters=10,
        decimate_ratio=0.5,
    )
    voxel_vol_mm3 = float(np.prod(mask_vol.spacing))
    int_arr = np.rint(mask_vol.array).astype(np.int32)

    for name in ("kidney", "tumor"):
        lbl_id = stats[name]["label_id"]
        vox_mm3 = float(np.count_nonzero(int_arr == lbl_id) * voxel_vol_mm3)
        rel_err = abs(stats[name]["volume_mm3"] - vox_mm3) / vox_mm3
        assert rel_err <= 0.05, f"{name} mesh vs voxel volume diff {rel_err:.4f} > 5%"

    # Total foreground consistency across all classes combined
    total_mesh_mm3 = sum(s["volume_mm3"] for s in stats.values())
    total_vox_mm3 = float(np.count_nonzero(int_arr > 0) * voxel_vol_mm3)
    assert abs(total_mesh_mm3 - total_vox_mm3) / total_vox_mm3 <= 0.05


def test_03_spacing_sensitivity() -> None:
    """3. SPACING SENSITIVITY: doubling z-spacing on the same mask doubles the world z-extent."""
    mask = np.zeros((20, 24, 24), dtype=bool)
    mask[4:14, 6:18, 6:18] = True

    _, stats_1x = mesh_from_mask(
        mask,
        spacing=(1.0, 1.0, 2.0),
        origin=(0.0, 0.0, 0.0),
        direction=np.eye(3),
        smoothing_iters=0,
        decimate_ratio=0.0,
    )
    _, stats_2x = mesh_from_mask(
        mask,
        spacing=(1.0, 1.0, 4.0),
        origin=(0.0, 0.0, 0.0),
        direction=np.eye(3),
        smoothing_iters=0,
        decimate_ratio=0.0,
    )
    z_extent_1x = stats_1x["bbox_size_mm"][2]
    z_extent_2x = stats_2x["bbox_size_mm"][2]
    assert z_extent_2x == pytest.approx(2.0 * z_extent_1x, rel=1e-4)
    assert stats_2x["bbox_size_mm"][0] == pytest.approx(stats_1x["bbox_size_mm"][0], rel=1e-4)


def test_04_input_dependence() -> None:
    """4. INPUT DEPENDENCE: two different masks/CT thresholds produce distinct meshes and hashes."""
    ct_vol = load_nifti(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz")
    mesh_300, stats_300 = mesh_from_ct_threshold(ct_vol, hu_threshold=300.0, step=3)
    mesh_600, stats_600 = mesh_from_ct_threshold(ct_vol, hu_threshold=600.0, step=3)

    hash_300 = hashlib.sha256(np.asarray(mesh_300.vertices, dtype=np.float32).tobytes()).hexdigest()
    hash_600 = hashlib.sha256(np.asarray(mesh_600.vertices, dtype=np.float32).tobytes()).hexdigest()
    assert stats_300["vertices"] != stats_600["vertices"]
    assert hash_300 != hash_600


def test_05_round_trip_stl_obj_glb() -> None:
    """5. ROUND-TRIP: STL, OBJ, GLB export and reload via trimesh preserve bbox and volume."""
    mask_vol = load_nifti(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz")
    meshes, stats = meshes_from_labelmap(
        mask_vol,
        label_names=KITS23_LABELS,
        smoothing_iters=6,
        decimate_ratio=0.5,
    )
    tumor = meshes["tumor"]
    expected_bbox = np.array(stats["tumor"]["bbox_size_mm"], dtype=float)
    expected_vol = float(stats["tumor"]["volume_mm3"])

    for fmt in ("stl", "obj", "glb"):
        raw_bytes = export_mesh(tumor, fmt, name="tumor")
        loaded = trimesh.load(trimesh.util.wrap_as_stream(raw_bytes), file_type=fmt)
        if isinstance(loaded, trimesh.Scene):
            reloaded_mesh = next(iter(loaded.geometry.values()))
        else:
            reloaded_mesh = loaded
        bbox = reloaded_mesh.bounds[1] - reloaded_mesh.bounds[0]
        assert np.allclose(bbox, expected_bbox, atol=0.05), f"{fmt} bbox mismatch: {bbox} vs {expected_bbox}"
        assert abs(abs(reloaded_mesh.volume) - expected_vol) / expected_vol <= 0.005

    # Also verify multi-structure scene GLB round-trip
    scene_bytes = export_scene(meshes, "glb")
    reloaded_scene = trimesh.load(trimesh.util.wrap_as_stream(scene_bytes), file_type="glb")
    assert set(reloaded_scene.geometry.keys()) == {"kidney", "tumor", "cyst"}


def test_06_dicom_path_ordering_rescale_and_warnings() -> None:
    """6. DICOM PATH: shuffled filenames sort by ImagePositionPatient, apply RescaleSlope/Intercept, and warn on single/non-uniform."""
    study_uid = generate_uid()
    series_uid = generate_uid()

    # Shuffled filenames vs physical z positions [0, 2, 4, 6, 8]
    shuffled_names = ["slice_99.dcm", "slice_02.dcm", "slice_41.dcm", "slice_00.dcm", "slice_17.dcm"]
    z_positions = [0.0, 2.0, 4.0, 6.0, 8.0]
    raw_values = [100, 200, 300, 400, 500]  # HU = raw * 2.0 - 1000.0 = [-800, -600, -400, -200, 0]

    with tempfile.TemporaryDirectory() as tmpdir:
        dpath = Path(tmpdir)
        for idx, (fname, z_mm, raw_val) in enumerate(zip(shuffled_names, z_positions, raw_values)):
            arr = np.full((16, 16), raw_val, dtype=np.int16)
            _write_synthetic_ct_slice(
                dpath / fname,
                arr,
                z_mm=z_mm,
                study_uid=study_uid,
                series_uid=series_uid,
                instance_num=5 - idx,  # intentionally reversed InstanceNumber too
            )

        vol = load_dicom_series(dpath)
        assert vol.shape_zyx == (5, 16, 16)
        assert vol.spacing == pytest.approx((0.8, 0.8, 2.0), abs=1e-4)
        # Verify slice order follows ImagePositionPatient (ascending z) and RescaleSlope/Intercept applied
        per_slice_means = [float(vol.array[k].mean()) for k in range(5)]
        assert per_slice_means == pytest.approx([-800.0, -600.0, -400.0, -200.0, 0.0], abs=1e-3)
        assert vol.warnings == []

    # Single DICOM slice must raise ValueError (Rule #5)
    with tempfile.TemporaryDirectory() as tmp_single:
        _write_synthetic_ct_slice(
            Path(tmp_single) / "only.dcm",
            np.zeros((16, 16), dtype=np.int16),
            z_mm=0.0,
            study_uid=study_uid,
            series_uid=generate_uid(),
            instance_num=1,
        )
        with pytest.raises(ValueError, match="fewer than 2 slices|Only 1 slice"):
            load_dicom_series(tmp_single)

    # Non-uniform slice spacing must emit a clear warning
    with tempfile.TemporaryDirectory() as tmp_nonunif:
        nu_uid = generate_uid()
        for i, z_mm in enumerate([0.0, 2.0, 4.0, 9.0, 11.0]):
            _write_synthetic_ct_slice(
                Path(tmp_nonunif) / f"s_{i}.dcm",
                np.zeros((16, 16), dtype=np.int16),
                z_mm=z_mm,
                study_uid=study_uid,
                series_uid=nu_uid,
                instance_num=i + 1,
            )
        with pytest.warns(UserWarning, match="Non-uniform slice spacing"):
            vol_nu = load_dicom_series(tmp_nonunif)
        assert any("Non-uniform slice spacing" in w for w in vol_nu.warnings)


def test_07_mask_mismatch_rejection_and_resampling_warning() -> None:
    """7. MASK MISMATCH: differing shape/spacing is either resampled with warning or rejected cleanly."""
    ct_nii = load_nifti(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz")
    mask_path = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz"

    # Case A: different grid in same physical frame -> resampled with explicit notice
    orig_img = sitk.ReadImage(str(mask_path))
    coarse_img = sitk.Resample(
        orig_img,
        (53, 256, 256),
        sitk.Transform(),
        sitk.sitkNearestNeighbor,
        orig_img.GetOrigin(),
        (5.0, 1.40625, 1.40625),
        orig_img.GetDirection(),
        0,
        orig_img.GetPixelID(),
    )
    with tempfile.TemporaryDirectory() as tmpdir:
        coarse_path = Path(tmpdir) / "mismatch_mask.nii.gz"
        sitk.WriteImage(coarse_img, str(coarse_path))
        aligned, notices, _ = load_and_align_mask(coarse_path, ct_nii)
        assert aligned.metadata["resampled_to_ct"] is True
        assert any("Resampled mask onto CT grid" in n for n in notices)

    # Case B: non-overlapping origin/frame -> rejected with ValueError
    ct_dcm = load_dicom_series(PROJECT_ROOT / "data" / "sample" / "c4kc_kits_00064_dicom")
    with pytest.raises(ValueError, match="zero overlapping foreground voxels"):
        load_and_align_mask(mask_path, ct_dcm)


def test_08_orientation_not_mirrored_and_signed_volume_positive() -> None:
    """8. ORIENTATION: signed volume > 0 and left/right kidney centroids match physical LPS CT coordinates."""
    mask_vol = load_nifti(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz")
    meshes, _ = meshes_from_labelmap(
        mask_vol,
        label_names=KITS23_LABELS,
        smoothing_iters=6,
        decimate_ratio=0.5,
    )
    kidney_mesh = meshes["kidney"]
    assert kidney_mesh.is_watertight is True
    assert float(kidney_mesh.volume) > 0.0

    # Compare the two main kidney mesh shells against voxel centroids mapped via voxel_to_physical
    parts = [p for p in kidney_mesh.split(only_watertight=True) if abs(p.volume) > 50_000.0]
    assert len(parts) == 2
    for part in parts:
        assert float(part.volume) > 0.0
    mesh_centroids_x = sorted(float(p.centroid[0]) for p in parts)

    # Compute ground-truth kidney centroids directly in voxel coordinates and transform via Volume.voxel_to_physical
    from scipy import ndimage

    labeled, num = ndimage.label(
        np.rint(mask_vol.array).astype(np.int32) == 1,
        structure=np.ones((3, 3, 3), dtype=int),
    )
    counts = np.bincount(labeled.ravel())
    counts[0] = 0
    main_ids = [int(i) for i in np.where(counts >= 1000)[0]]
    assert len(main_ids) == 2
    zyx_centroids = ndimage.center_of_mass(np.ones_like(labeled), labeled, index=main_ids)
    # Convert (z, y, x) -> (x, y, z) index order for Volume.voxel_to_physical
    ijk_xyz = np.array([[c[2], c[1], c[0]] for c in zyx_centroids], dtype=np.float64)
    phys_centroids = mask_vol.voxel_to_physical(ijk_xyz)
    vox_centroids_x = sorted(float(x) for x in phys_centroids[:, 0])

    # Left and right kidney LPS X centroids must match within 2.0 mm (not mirrored)
    assert abs(mesh_centroids_x[0] - vox_centroids_x[0]) < 2.0
    assert abs(mesh_centroids_x[1] - vox_centroids_x[1]) < 2.0
