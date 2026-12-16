"""Thin Streamlit UI entrypoint for SurgiTwin – 3D Medical Reconstruction."""

from __future__ import annotations

import hashlib
import os
from pathlib import Path
import tempfile
import time
from typing import Any

import numpy as np
import streamlit as st

from core.backend_link import (
    BackendLink,
    LinkResponse,
    MAX_RADIOLOGY_REPORT_CHARS,
    extract_pdf_text,
    validate_patient_id,
    validate_study_id,
    zip_package_directory,
)
from core.export import export_mesh, export_metadata_json, export_scene, get_structure_color
from core.io_loader import load_dicom_series, load_nifti
from core.meshing import (
    KITS23_LABELS,
    TOTALSEGMENTATOR_LABELS,
    mesh_from_ct_threshold,
    meshes_from_labelmap,
)
from core.package_builder import build_patient_model_package, validate_package_metadata
from core.segmentation import (
    TOTALSEG_CPU_EXPECTED_RUNTIME,
    is_totalsegmentator_available,
    load_and_align_mask,
    run_totalsegmentator,
)
from core.stone_insertion import (
    ASSUMED_STONE_DENSITY_LABEL,
    SYNTHETIC_STONE_PROVENANCE,
    find_stone_candidates_hu,
    generate_synthetic_stone_inside_mesh,
)
from core.viewer import build_3d_meshes_figure, build_slice_figure
from core.volume import Volume

SAMPLE_DIR = Path(__file__).resolve().parent / "data" / "sample" / "kits23_case_00064"
SAMPLE_CT_PATH = SAMPLE_DIR / "imaging.nii.gz"
SAMPLE_MASK_PATH = SAMPLE_DIR / "segmentation.nii.gz"
SHOW_RADIOLOGY_REPORT_UI = os.environ.get("SURGITWIN_SHOW_RADIOLOGY", "0") == "1"

WINDOW_PRESETS: dict[str, tuple[float, float]] = {
    "Abdomen (L: 40, W: 400)": (40.0, 400.0),
    "Soft Tissue (L: 50, W: 350)": (50.0, 350.0),
    "Bone (L: 300, W: 1500)": (300.0, 1500.0),
    "Lung (L: -600, W: 1500)": (-600.0, 1500.0),
    "Custom": (40.0, 400.0),
}

LABEL_PRESETS: dict[str, dict[int, str] | None] = {
    "Auto-detect (KiTS23 / TotalSegmentator)": None,
    "KiTS23 (1=kidney, 2=tumor, 3=cyst)": KITS23_LABELS,
    "TotalSegmentator": TOTALSEGMENTATOR_LABELS,
    "Numeric IDs only": {},
}


def _inject_css() -> None:
    """Apply clean dark-navy / blue / cyan styling and consistent cards."""
    st.markdown(
        """
        <style>
        .stApp {
            background-color: #0A1128;
            color: #FFFFFF;
        }
        [data-testid="stSidebar"] {
            background-color: #0E1736;
            border-right: 1px solid #1E2D5A;
        }
        .surgitwin-title {
            font-size: 1.85rem;
            font-weight: 700;
            color: #FFFFFF;
            margin-bottom: 0.15rem;
            letter-spacing: -0.01em;
        }
        .surgitwin-subtitle {
            font-size: 0.95rem;
            color: #22D3EE;
            margin-bottom: 0.75rem;
        }
        .step-bar {
            display: flex;
            flex-wrap: wrap;
            gap: 0.45rem;
            margin-bottom: 1rem;
            padding: 0.55rem 0.75rem;
            background-color: #111C3D;
            border: 1px solid #1F6FEB55;
            border-radius: 8px;
            font-size: 0.85rem;
        }
        .step-pill {
            padding: 0.2rem 0.55rem;
            border-radius: 999px;
            color: #94A3B8;
            border: 1px solid #1E2D5A;
        }
        .step-pill-done {
            color: #22D3EE;
            border-color: #22D3EE88;
            background-color: #22D3EE14;
            font-weight: 600;
        }
        .step-pill-active {
            color: #FFFFFF;
            border-color: #1F6FEB;
            background-color: #1F6FEB;
            font-weight: 600;
        }
        .section-label {
            color: #22D3EE;
            font-weight: 600;
            font-size: 0.92rem;
            margin-top: 0.45rem;
            margin-bottom: 0.25rem;
        }
        .empty-card {
            background-color: #111C3D;
            border: 1px dashed #1F6FEB88;
            border-radius: 10px;
            padding: 1.35rem 1.5rem;
            margin-top: 0.5rem;
        }
        .surgitwin-footer {
            margin-top: 2.2rem;
            padding-top: 0.75rem;
            border-top: 1px solid #1E2D5A;
            color: #94A3B8;
            font-size: 0.82rem;
            text-align: center;
        }
        [data-testid="stMetric"] {
            background-color: #111C3D;
            border: 1px solid #1F6FEB55;
            border-radius: 8px;
            padding: 0.65rem 0.85rem;
        }
        [data-testid="stMetricLabel"] {
            color: #22D3EE;
        }
        </style>
        """,
        unsafe_allow_html=True,
    )


def _render_flow_bar(has_volume: bool, has_mask_or_ai: bool, has_meshes: bool) -> None:
    """Render the 5-step guided flow bar across the top of the workspace."""
    steps = [
        ("1 Upload", has_volume, not has_volume),
        ("2 Segmentation", has_mask_or_ai or has_meshes, has_volume and not has_meshes),
        ("3 Generate", has_meshes, has_volume and not has_meshes),
        ("4 Inspect", has_meshes, has_meshes),
        ("5 Download", has_meshes, has_meshes),
    ]
    pills: list[str] = []
    for label, done, active in steps:
        cls = "step-pill"
        if done:
            cls = "step-pill step-pill-done"
        elif active:
            cls = "step-pill step-pill-active"
        pills.append(f'<span class="{cls}">{label}</span>')
    st.markdown(f'<div class="step-bar">{" → ".join(pills)}</div>', unsafe_allow_html=True)


@st.cache_data(show_spinner=False)
def _cached_load_nifti_bytes(file_bytes: bytes, filename: str) -> Volume:
    """Write uploaded NIfTI bytes to a temporary file and load via core.io_loader."""
    safe_name = Path(filename).name
    with tempfile.TemporaryDirectory() as tmpdir:
        target = Path(tmpdir) / safe_name
        target.write_bytes(file_bytes)
        return load_nifti(target)


@st.cache_data(show_spinner=False)
def _cached_load_dicom_payload(files_payload: tuple[tuple[str, bytes], ...]) -> Volume:
    """Load DICOM series from either a single .zip or multiple .dcm byte payloads."""
    with tempfile.TemporaryDirectory() as tmpdir:
        tmp_path = Path(tmpdir)
        if len(files_payload) == 1 and files_payload[0][0].lower().endswith(".zip"):
            zip_path = tmp_path / Path(files_payload[0][0]).name
            zip_path.write_bytes(files_payload[0][1])
            return load_dicom_series(zip_path)

        for idx, (fname, data) in enumerate(files_payload):
            safe_name = Path(fname).name
            out_file = tmp_path / f"{idx:04d}_{safe_name}"
            out_file.write_bytes(data)
        return load_dicom_series(tmp_path)


def _format_metadata_rows(items: dict[str, Any]) -> list[dict[str, str]]:
    """Convert a metadata dictionary into clean Property/Value rows for st.dataframe."""
    rows: list[dict[str, str]] = []
    for key, val in items.items():
        if key == "warnings":
            display = "; ".join(str(w) for w in val) if val else "None"
        elif isinstance(val, (list, tuple)):
            display = ", ".join(str(x) for x in val)
        elif isinstance(val, dict):
            display = ", ".join(f"{k}={v}" for k, v in val.items())
        elif val is None or val == "":
            display = "—"
        else:
            display = str(val)
        rows.append({"Property": str(key), "Value": display})
    return rows


def _clear_mesh_state() -> None:
    """Clear previously generated 3D meshes when the underlying CT scan changes."""
    for key in (
        "meshes",
        "meshes_stats",
        "mesh_mode",
        "aligned_mask_vol",
        "mask_notices",
        "label_map",
        "stage_timings",
        "export_cache",
        "ct_iso_threshold",
        "mask_filename_used",
        "mask_sha256",
        "hu_candidates",
    ):
        st.session_state.pop(key, None)


def _load_sample_case_into_session() -> None:
    """Load real KiTS23 sample CT and segmentation mask from data/sample/."""
    if not SAMPLE_CT_PATH.is_file():
        raise FileNotFoundError(f"Sample CT not found at {SAMPLE_CT_PATH}")

    ct_bytes = SAMPLE_CT_PATH.read_bytes()
    vol = _cached_load_nifti_bytes(ct_bytes, SAMPLE_CT_PATH.name)
    st.session_state["volume"] = vol
    st.session_state["loaded_source_key"] = ("sample", SAMPLE_CT_PATH.name, len(ct_bytes))
    st.session_state["input_filename"] = f"sample/{SAMPLE_CT_PATH.parent.name}/{SAMPLE_CT_PATH.name}"
    st.session_state["input_sha256"] = hashlib.sha256(ct_bytes).hexdigest()
    _clear_mesh_state()

    if SAMPLE_MASK_PATH.is_file():
        mask_bytes = SAMPLE_MASK_PATH.read_bytes()
        st.session_state["sample_mask_bytes"] = mask_bytes
        st.session_state["sample_mask_filename"] = SAMPLE_MASK_PATH.name
    else:
        st.session_state.pop("sample_mask_bytes", None)
        st.session_state.pop("sample_mask_filename", None)


def _run_3d_pipeline(
    volume: Volume,
    mask_bytes: bytes | None,
    mask_filename: str | None,
    label_preset_name: str,
    use_totalseg: bool,
    insert_synthetic_stone: bool,
    smoothing_iters: int,
    decimate_ratio: float,
    iso_threshold_hu: float,
    iso_step: int,
) -> None:
    """Execute load/validate -> mesh -> stats -> viewer/export prep with st.status timings."""
    timings: dict[str, float] = {}

    with st.status("Generating 3D model...", expanded=True) as status:
        progress = st.progress(5, text="Stage 1/4: Preparing inputs...")

        aligned_mask: Volume | None = None
        notices: list[str] = []
        label_map: dict[int, str] = {}
        mask_sha256: str | None = None

        if mask_bytes is not None and mask_filename is not None:
            t0 = time.perf_counter()
            st.write("Stage 1/4 — Loading & validating segmentation mask against CT grid...")
            mask_sha256 = hashlib.sha256(mask_bytes).hexdigest()
            with tempfile.TemporaryDirectory() as tmpdir:
                mpath = Path(tmpdir) / Path(mask_filename).name
                mpath.write_bytes(mask_bytes)
                preset = LABEL_PRESETS[label_preset_name]
                aligned_mask, notices, label_map = load_and_align_mask(
                    mpath,
                    reference_volume=volume,
                    label_names=preset,
                )
            timings["validate_mask_s"] = round(time.perf_counter() - t0, 3)
            for note in notices:
                st.write(f"• {note}")
            progress.progress(30, text="Stage 2/4: Extracting 3D surface meshes...")

            t1 = time.perf_counter()
            st.write("Stage 2/4 — Running marching cubes, Taubin smoothing, and decimation...")
            meshes, meshes_stats = meshes_from_labelmap(
                aligned_mask,
                label_names=label_map,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
            )
            voxel_vol_mm3 = float(np.prod(aligned_mask.spacing))
            int_mask = np.rint(aligned_mask.array).astype(np.int32)
            for _, st_dict in meshes_stats.items():
                lbl_id = int(st_dict["label_id"])
                vox_count = int(np.count_nonzero(int_mask == lbl_id))
                vox_mm3 = float(vox_count * voxel_vol_mm3)
                mesh_mm3 = float(st_dict["volume_mm3"])
                st_dict["voxel_count"] = vox_count
                st_dict["voxel_volume_mm3"] = round(vox_mm3, 2)
                st_dict["voxel_volume_ml"] = round(vox_mm3 / 1000.0, 3)
                st_dict["voxel_vs_mesh_ratio"] = (
                    round(mesh_mm3 / vox_mm3, 4) if (vox_mm3 > 0 and st_dict["is_watertight"]) else None
                )
                st_dict["provenance"] = "Uploaded / sample segmentation mask"
            timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)
            mesh_mode = "segmentation"
        elif use_totalseg:
            t0 = time.perf_counter()
            st.write("Stage 1/4 — Running TotalSegmentator (--fast, --roi_subset kidney_left kidney_right)...")
            log_box = st.empty()
            log_tail: list[str] = []

            def _stream_log(line: str) -> None:
                log_tail.append(line)
                log_box.code("\n".join(log_tail[-8:]))

            aligned_mask, label_map, notices = run_totalsegmentator(
                volume,
                task="total",
                roi_subset=("kidney_left", "kidney_right"),
                fast=True,
                device="cpu",
                progress_callback=_stream_log,
            )
            timings["totalseg_inference_s"] = round(time.perf_counter() - t0, 3)
            for note in notices:
                st.write(f"• {note}")
            progress.progress(35, text="Stage 2/4: Extracting 3D surface meshes...")

            t1 = time.perf_counter()
            st.write("Stage 2/4 — Running marching cubes, Taubin smoothing, and decimation...")
            meshes, meshes_stats = meshes_from_labelmap(
                aligned_mask,
                label_names=label_map,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
            )
            voxel_vol_mm3 = float(np.prod(aligned_mask.spacing))
            int_mask = np.rint(aligned_mask.array).astype(np.int32)
            for _, st_dict in meshes_stats.items():
                lbl_id = int(st_dict["label_id"])
                vox_count = int(np.count_nonzero(int_mask == lbl_id))
                vox_mm3 = float(vox_count * voxel_vol_mm3)
                mesh_mm3 = float(st_dict["volume_mm3"])
                st_dict["voxel_count"] = vox_count
                st_dict["voxel_volume_mm3"] = round(vox_mm3, 2)
                st_dict["voxel_volume_ml"] = round(vox_mm3 / 1000.0, 3)
                st_dict["voxel_vs_mesh_ratio"] = (
                    round(mesh_mm3 / vox_mm3, 4) if (vox_mm3 > 0 and st_dict["is_watertight"]) else None
                )
                st_dict["provenance"] = "Uploaded / sample segmentation mask"
            timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)
            mesh_mode = "segmentation"
        else:
            t0 = time.perf_counter()
            st.write(f"Stage 1/4 — No mask uploaded; using CT threshold (>= {iso_threshold_hu:.0f} HU)...")
            timings["validate_mask_s"] = round(time.perf_counter() - t0, 3)
            progress.progress(30, text="Stage 2/4: Extracting CT isosurface...")

            t1 = time.perf_counter()
            st.write("Stage 2/4 — Running downsampled marching cubes + Taubin smoothing...")
            iso_name = f"ct_isosurface_{int(round(iso_threshold_hu))}hu"
            iso_mesh, iso_stats = mesh_from_ct_threshold(
                volume,
                hu_threshold=iso_threshold_hu,
                step=iso_step,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
            )
            sub_arr = volume.array[::iso_step, ::iso_step, ::iso_step]
            vox_count = int(np.count_nonzero(sub_arr >= iso_threshold_hu))
            stepped_vox_mm3 = float(np.prod(volume.spacing) * (iso_step ** 3))
            vox_mm3 = float(vox_count * stepped_vox_mm3)
            mesh_mm3 = float(iso_stats["volume_mm3"])
            iso_stats["voxel_count"] = vox_count
            iso_stats["voxel_volume_mm3"] = round(vox_mm3, 2)
            iso_stats["voxel_volume_ml"] = round(vox_mm3 / 1000.0, 3)
            iso_stats["voxel_vs_mesh_ratio"] = (
                round(mesh_mm3 / vox_mm3, 4) if (vox_mm3 > 0 and iso_stats["is_watertight"]) else None
            )
            iso_stats["provenance"] = "CT isosurface (not a segmentation)"
            meshes = {iso_name: iso_mesh}
            meshes_stats = {iso_name: iso_stats}
            mesh_mode = "ct_isosurface"
            timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)

        if not meshes:
            raise ValueError("No valid 3D surfaces could be generated from the input.")

        hu_candidates: dict[str, Any] | None = None
        if aligned_mask is not None:
            kidney_ids = tuple(
                k for k, v in label_map.items() if v in ("kidney", "kidney_left", "kidney_right")
            )
            if kidney_ids:
                hu_candidates = find_stone_candidates_hu(
                    volume,
                    aligned_mask,
                    hu_threshold=300.0,
                    kidney_label_ids=kidney_ids,
                )

        if insert_synthetic_stone and aligned_mask is not None:
            left_target_mesh = None
            if "kidney_left" in meshes:
                left_target_mesh = meshes["kidney_left"]
            elif "kidney" in meshes:
                parts = [p for p in meshes["kidney"].split(only_watertight=True) if abs(p.volume) > 10_000.0]
                if parts:
                    left_target_mesh = max(parts, key=lambda p: float(p.centroid[0]))
            if left_target_mesh is not None:
                stone_mesh, stone_info = generate_synthetic_stone_inside_mesh(
                    left_target_mesh,
                    diameter_units=8.0,
                    unit_scale_to_mm=1.0,
                    seed=42,
                    medial_low_x=True,
                )
                stone_key = "stone_001 (SYNTHETIC)"
                meshes[stone_key] = stone_mesh
                meshes_stats[stone_key] = {
                    "vertices": stone_info["vertices"],
                    "faces": stone_info["faces"],
                    "surface_area_mm2": round(float(stone_mesh.area), 2),
                    "volume_mm3": stone_info["volume_mm3"],
                    "volume_ml": stone_info["volume_ml"],
                    "is_watertight": stone_info["watertight"],
                    "bbox_size_mm": [
                        round(float(x), 2) for x in (stone_mesh.bounds[1] - stone_mesh.bounds[0])
                    ],
                    "synthetic": True,
                    "provenance": SYNTHETIC_STONE_PROVENANCE,
                    "diameter_mm": stone_info["diameter_mm"],
                    "assumed_density_label": ASSUMED_STONE_DENSITY_LABEL,
                    "voxel_count": "N/A (SYNTHETIC)",
                    "voxel_volume_mm3": "N/A (SYNTHETIC)",
                    "voxel_volume_ml": "N/A (SYNTHETIC)",
                    "voxel_vs_mesh_ratio": None,
                }

        progress.progress(70, text="Stage 3/4: Computing metrics & preparing exports...")
        t2 = time.perf_counter()
        st.write("Stage 3/4 — Building STL, OBJ, GLB, and JSON export buffers...")
        export_colors = {
            name: (get_structure_color("stone") if "synthetic" in name.lower() else get_structure_color(name, idx))
            for idx, name in enumerate(meshes)
        }
        export_cache: dict[str, Any] = {
            "per_stl": {
                name: export_mesh(m, "stl", name=name, color=export_colors[name])
                for name, m in meshes.items()
            },
            "zip_stl": export_scene(meshes, "stl", colors=export_colors),
            "scene_obj": export_scene(meshes, "obj", colors=export_colors),
            "scene_glb": export_scene(meshes, "glb", colors=export_colors),
            "metadata_json": export_metadata_json(volume, meshes_stats, label_map=label_map),
        }
        timings["stats_and_export_prep_s"] = round(time.perf_counter() - t2, 3)

        progress.progress(90, text="Stage 4/4: Updating interactive 3D viewer...")
        t3 = time.perf_counter()
        st.session_state["meshes"] = meshes
        st.session_state["meshes_stats"] = meshes_stats
        st.session_state["mesh_mode"] = mesh_mode
        st.session_state["aligned_mask_vol"] = aligned_mask
        st.session_state["mask_notices"] = notices
        st.session_state["label_map"] = label_map
        st.session_state["export_cache"] = export_cache
        st.session_state["ct_iso_threshold"] = iso_threshold_hu
        st.session_state["mask_filename_used"] = mask_filename
        st.session_state["mask_sha256"] = mask_sha256
        st.session_state["hu_candidates"] = hu_candidates
        for name in meshes:
            st.session_state[f"vis_{name}"] = True
        timings["viewer_prep_s"] = round(time.perf_counter() - t3, 3)
        timings["total_s"] = round(sum(timings.values()), 3)
        st.session_state["stage_timings"] = timings

        progress.progress(100, text="3D model ready.")
        status.update(
            label=f"3D model ready ({len(meshes)} structure(s) in {timings['total_s']:.2f}s)",
            state="complete",
        )


def _render_sidebar() -> dict[str, Any]:
    """Render sidebar controls for CT upload, sample loading, segmentation, and mesh options."""
    with st.sidebar:
        st.markdown('<div class="section-label">1. CT Scan</div>', unsafe_allow_html=True)
        if st.button("Load sample case (KiTS23)", use_container_width=True):
            try:
                with st.spinner("Loading KiTS23 case_00064 CT and ground-truth mask..."):
                    _load_sample_case_into_session()
                st.success("Loaded KiTS23 case_00064 (CT + kidney/tumor/cyst mask).")
            except Exception as exc:
                st.error(f"Could not load sample case: {exc}")

        input_mode = st.radio(
            "Input format",
            options=["NIfTI (.nii / .nii.gz)", "DICOM series (.zip or multiple .dcm)"],
            label_visibility="collapsed",
        )

        if input_mode.startswith("NIfTI"):
            uploaded_nii = st.file_uploader(
                "Upload CT volume (.nii or .nii.gz)",
                type=["nii", "gz"],
                accept_multiple_files=False,
                key="nifti_uploader",
            )
            if uploaded_nii is not None:
                source_key = ("nifti", uploaded_nii.name, uploaded_nii.size)
                if st.session_state.get("loaded_source_key") != source_key:
                    try:
                        with st.spinner("Loading NIfTI CT volume..."):
                            with st.status("Loading NIfTI CT volume...", expanded=False) as status:
                                progress = st.progress(25, text="Reading uploaded NIfTI file...")
                                raw_bytes = uploaded_nii.getvalue()
                                vol = _cached_load_nifti_bytes(raw_bytes, uploaded_nii.name)
                                progress.progress(100, text="Volume ready.")
                                st.session_state["volume"] = vol
                                st.session_state["loaded_source_key"] = source_key
                                st.session_state["input_filename"] = uploaded_nii.name
                                st.session_state["input_sha256"] = hashlib.sha256(raw_bytes).hexdigest()
                                st.session_state.pop("sample_mask_bytes", None)
                                st.session_state.pop("sample_mask_filename", None)
                                _clear_mesh_state()
                                status.update(label="NIfTI CT volume loaded", state="complete")
                    except Exception as exc:
                        st.session_state.pop("volume", None)
                        st.session_state.pop("loaded_source_key", None)
                        _clear_mesh_state()
                        st.error(f"Could not load NIfTI file '{uploaded_nii.name}': {exc}")
        else:
            uploaded_dcm = st.file_uploader(
                "Upload DICOM .zip or multiple .dcm files",
                type=["dcm", "zip"],
                accept_multiple_files=True,
                key="dicom_uploader",
            )
            if uploaded_dcm:
                source_key = (
                    "dicom",
                    tuple(sorted((f.name, f.size) for f in uploaded_dcm)),
                )
                if st.session_state.get("loaded_source_key") != source_key:
                    try:
                        with st.spinner("Loading DICOM series..."):
                            with st.status("Loading DICOM series...", expanded=False) as status:
                                progress = st.progress(20, text="Sorting slices by ImagePositionPatient...")
                                payload = tuple((f.name, f.getvalue()) for f in uploaded_dcm)
                                vol = _cached_load_dicom_payload(payload)
                                progress.progress(100, text="DICOM volume ready.")
                                st.session_state["volume"] = vol
                                st.session_state["loaded_source_key"] = source_key
                                hasher = hashlib.sha256()
                                for fname, fbytes in sorted(payload, key=lambda x: x[0]):
                                    hasher.update(fname.encode("utf-8"))
                                    hasher.update(fbytes)
                                st.session_state["input_filename"] = (
                                    uploaded_dcm[0].name
                                    if len(uploaded_dcm) == 1
                                    else f"{len(uploaded_dcm)} DICOM files ({uploaded_dcm[0].name} ...)"
                                )
                                st.session_state["input_sha256"] = hasher.hexdigest()
                                st.session_state.pop("sample_mask_bytes", None)
                                st.session_state.pop("sample_mask_filename", None)
                                _clear_mesh_state()
                                status.update(label="DICOM series loaded", state="complete")
                    except Exception as exc:
                        st.session_state.pop("volume", None)
                        st.session_state.pop("loaded_source_key", None)
                        _clear_mesh_state()
                        st.error(f"Could not load DICOM series: {exc}")

        st.divider()
        st.markdown('<div class="section-label">2. Segmentation</div>', unsafe_allow_html=True)
        mask_file = st.file_uploader(
            "Optional segmentation mask (.nii / .nii.gz)",
            type=["nii", "gz"],
            accept_multiple_files=False,
            key="mask_uploader",
        )
        effective_mask_bytes: bytes | None = (
            mask_file.getvalue() if mask_file is not None else st.session_state.get("sample_mask_bytes")
        )
        effective_mask_name: str | None = (
            mask_file.name if mask_file is not None else st.session_state.get("sample_mask_filename")
        )

        if mask_file is None and effective_mask_name is not None:
            st.caption(f"Sample mask staged: `{effective_mask_name}` (upload a file above to override).")
            if st.button("Clear sample mask (use CT threshold)", use_container_width=True):
                st.session_state.pop("sample_mask_bytes", None)
                st.session_state.pop("sample_mask_filename", None)
                effective_mask_bytes = None
                effective_mask_name = None

        label_preset_name = "Auto-detect (KiTS23 / TotalSegmentator)"
        insert_synthetic_stone = False
        if effective_mask_name is not None:
            label_preset_name = st.selectbox(
                "Mask label preset",
                options=list(LABEL_PRESETS.keys()),
                index=0,
            )
            insert_synthetic_stone = st.checkbox(
                "Insert SYNTHETIC test stone (~8 mm, kidney_left) — NOT a patient finding",
                value=False,
                help=(
                    "SYNTHETIC – inserted for simulation testing, not a patient finding. "
                    "Places an ~8 mm irregular blob inside the left kidney sinus."
                ),
            )

        totalseg_ready = is_totalsegmentator_available()
        use_totalseg = st.checkbox(
            "Run pretrained segmentation (TotalSegmentator)",
            value=False,
            disabled=(not totalseg_ready or effective_mask_bytes is not None),
            help=(
                "Runs TotalSegmentator (--fast, --roi_subset kidney_left kidney_right). "
                "Segments kidneys/organs; does NOT segment kidney stones."
            ),
        )
        if not totalseg_ready:
            st.info(
                "Optional TotalSegmentator is not installed in `.venv`. "
                "To enable pretrained kidney segmentation, install `requirements-ai.txt` "
                "(`pip install -r requirements-ai.txt`, requires PyTorch + ~135 MB–1.2 GB weights; "
                f"{TOTALSEG_CPU_EXPECTED_RUNTIME})."
            )

        iso_threshold_hu = 300.0
        iso_step = 2
        if effective_mask_bytes is None and not use_totalseg:
            st.caption("No mask staged — CT isosurface mode (e.g. Bone >= 300 HU, Skin >= -300 HU).")
            iso_threshold_hu = st.slider(
                "CT Isosurface Threshold (HU)",
                min_value=-500.0,
                max_value=1500.0,
                value=300.0,
                step=25.0,
            )
            iso_step = st.slider(
                "CT Isosurface Downsample Step",
                min_value=1,
                max_value=4,
                value=2,
                step=1,
            )

        st.divider()
        st.markdown('<div class="section-label">3. Mesh options</div>', unsafe_allow_html=True)
        smoothing_iters = st.slider("Smoothing iterations (Taubin)", min_value=0, max_value=30, value=10, step=2)
        decimate_ratio = st.slider(
            "Mesh decimation ratio",
            min_value=0.0,
            max_value=0.9,
            value=0.5,
            step=0.05,
        )

        volume: Volume | None = st.session_state.get("volume")
        generate_clicked = st.button(
            "Generate 3D Model",
            type="primary",
            use_container_width=True,
            disabled=(volume is None),
        )

        st.divider()
        st.markdown('<div class="section-label">4. Simulator Backend</div>', unsafe_allow_html=True)
        backend_url = st.text_input(
            "Backend Base URL",
            value="http://127.0.0.1:8000",
            key="backend_base_url",
        )
        backend_api_key = st.text_input(
            "Backend API Key",
            value="svc-key",
            type="password",
            key="backend_api_key",
            help="Sent via X-API-Key header; never logged or saved to disk.",
        )

    return {
        "mask_bytes": effective_mask_bytes,
        "mask_filename": effective_mask_name,
        "label_preset_name": label_preset_name,
        "use_totalseg": use_totalseg,
        "insert_synthetic_stone": insert_synthetic_stone,
        "smoothing_iters": smoothing_iters,
        "decimate_ratio": decimate_ratio,
        "iso_threshold_hu": iso_threshold_hu,
        "iso_step": iso_step,
        "generate_clicked": generate_clicked,
        "backend_url": backend_url,
        "backend_api_key": backend_api_key,
    }


def _render_ct_viewer(volume: Volume | None) -> None:
    """Render Axial / Coronal / Sagittal MPR views with physical aspect ratios and optional mask overlay."""
    if volume is None:
        st.markdown(
            '<div class="empty-card"><b>Upload a CT to begin.</b> Use the sidebar to upload a '
            "NIfTI volume, DICOM series, or click <b>Load sample case (KiTS23)</b>.</div>",
            unsafe_allow_html=True,
        )
        return

    summary = volume.summary()
    for warn in summary["warnings"]:
        st.warning(warn)

    nz, ny, nx = summary["dimensions_zyx"]
    sx, sy, sz = summary["spacing_mm"]
    px, py, pz = summary["physical_size_mm"]

    c1, c2, c3, c4 = st.columns(4)
    c1.metric("Dimensions (z × y × x)", f"{nz} × {ny} × {nx}")
    c2.metric("Voxel Spacing x×y×z (mm)", f"{sx:.3f} × {sy:.3f} × {sz:.3f}")
    c3.metric("Physical Size x×y×z (mm)", f"{px:.1f} × {py:.1f} × {pz:.1f}")
    c4.metric("Orientation", summary["orientation_code"])

    aligned_mask: Volume | None = st.session_state.get("aligned_mask_vol")
    label_map: dict[int, str] = st.session_state.get("label_map", {})

    ctrl_col1, ctrl_col2, ctrl_col3, ctrl_col4 = st.columns([1.3, 1.0, 1.0, 0.9])
    with ctrl_col1:
        preset = st.selectbox("Window / Level preset", options=list(WINDOW_PRESETS.keys()), index=0)
    preset_level, preset_width = WINDOW_PRESETS[preset]

    with ctrl_col2:
        win_level = st.slider(
            "Window Level (HU)",
            min_value=-1000.0,
            max_value=1000.0,
            value=float(preset_level),
            step=10.0,
            disabled=(preset != "Custom"),
        )
    with ctrl_col3:
        win_width = st.slider(
            "Window Width (HU)",
            min_value=50.0,
            max_value=3000.0,
            value=float(preset_width),
            step=25.0,
            disabled=(preset != "Custom"),
        )
    with ctrl_col4:
        overlay_mask = st.checkbox(
            "Overlay mask",
            value=(aligned_mask is not None),
            disabled=(aligned_mask is None),
        )

    col_ax, col_cor, col_sag = st.columns(3)
    for col, plane, label in (
        (col_ax, "axial", "Axial"),
        (col_cor, "coronal", "Coronal"),
        (col_sag, "sagittal", "Sagittal"),
    ):
        with col:
            count = volume.get_slice_count(plane)
            idx = st.slider(
                f"{label} slice",
                min_value=0,
                max_value=max(0, count - 1),
                value=count // 2,
                key=f"slider_{plane}",
            )
            slice_view = volume.get_slice(plane, idx)
            mask_slice = (
                aligned_mask.get_slice(plane, idx).image
                if (overlay_mask and aligned_mask is not None)
                else None
            )
            fig = build_slice_figure(
                slice_view,
                window_level=win_level,
                window_width=win_width,
                title=f"{label} {idx}/{count - 1} (aspect {slice_view.aspect_ratio:.2f})",
                mask_slice=mask_slice,
                mask_label_names=label_map,
            )
            st.plotly_chart(fig, use_container_width=True, key=f"plot_{plane}")


def _render_metadata_tab(volume: Volume | None) -> None:
    """Render volume summary, source header metadata, and stage timing tables."""
    if volume is None:
        st.markdown(
            '<div class="empty-card"><b>Upload a CT to begin.</b> Volume dimensions, physical spacing, '
            "orientation, and DICOM/NIfTI metadata will appear here.</div>",
            unsafe_allow_html=True,
        )
        return

    st.subheader("Volume Summary (Physical Coordinates)")
    st.dataframe(_format_metadata_rows(volume.summary()), use_container_width=True, hide_index=True)

    st.subheader(f"{volume.source_type} Header Metadata")
    st.dataframe(_format_metadata_rows(volume.metadata), use_container_width=True, hide_index=True)

    timings: dict[str, float] | None = st.session_state.get("stage_timings")
    if timings:
        st.subheader("Last 3D Reconstruction Stage Timings (s)")
        st.dataframe(_format_metadata_rows(timings), use_container_width=True, hide_index=True)


def _render_3d_tab(volume: Volume | None) -> None:
    """Render interactive 3D Mesh3d viewer, axial CT thumbnail, stats panel, verification, and downloads."""
    if volume is None:
        st.markdown(
            '<div class="empty-card"><b>Upload a CT to begin.</b> Upload a NIfTI volume or DICOM series '
            "in the sidebar — or click <b>Load sample case (KiTS23)</b> for an instant demo — then click "
            "<b>Generate 3D Model</b>.</div>",
            unsafe_allow_html=True,
        )
        return

    meshes: dict[str, Any] | None = st.session_state.get("meshes")
    meshes_stats: dict[str, dict[str, Any]] | None = st.session_state.get("meshes_stats")
    if not meshes or not meshes_stats:
        st.markdown(
            '<div class="empty-card">CT volume loaded. Review your segmentation or threshold option in '
            "Section 2, then click <b>Generate 3D Model</b> in the sidebar.</div>",
            unsafe_allow_html=True,
        )
        return

    mesh_mode = st.session_state.get("mesh_mode", "segmentation")
    if mesh_mode == "ct_isosurface":
        thr = st.session_state.get("ct_iso_threshold", 300.0)
        st.warning(f"CT isosurface, not a segmentation (intensity >= {thr:.0f} HU).")
    else:
        for note in st.session_state.get("mask_notices", []):
            if "mismatch" in note.lower() or "resampled" in note.lower():
                st.warning(note)
            else:
                st.info(note)
    if any(st_dict.get("synthetic") for st_dict in meshes_stats.values()):
        st.warning(
            f"{SYNTHETIC_STONE_PROVENANCE}. "
            "The displayed 'stone_001 (SYNTHETIC)' mesh is artificially inserted for simulation testing only."
        )

    # Interactive visibility & opacity controls (read from session_state; no mesh recomputation)
    st.session_state.setdefault("camera_reset_id", 0)
    ctrl_cols = st.columns([2.2, 1.3, 0.8])
    with ctrl_cols[0]:
        st.markdown("**Structures**")
        chk_cols = st.columns(max(1, len(meshes)))
        visible_structures: list[str] = []
        for idx, name in enumerate(meshes):
            rgba = (
                get_structure_color("stone")
                if "synthetic" in name.lower()
                else get_structure_color(name, idx)
            )
            hex_c = f"#{rgba[0]:02X}{rgba[1]:02X}{rgba[2]:02X}"
            with chk_cols[idx % len(chk_cols)]:
                checked = st.checkbox(name, value=True, key=f"vis_{name}")
                st.markdown(
                    f'<span style="color:{hex_c};font-size:0.78rem;">● {name}</span>',
                    unsafe_allow_html=True,
                )
                if checked:
                    visible_structures.append(name)
    with ctrl_cols[1]:
        opacity = st.slider("Mesh opacity", min_value=0.1, max_value=1.0, value=0.85, step=0.05, key="mesh_opacity")
    with ctrl_cols[2]:
        st.markdown("&nbsp;", unsafe_allow_html=True)
        if st.button("Reset camera", use_container_width=True):
            st.session_state["camera_reset_id"] += 1

    col_3d, col_thumb = st.columns([2.35, 1.0])
    with col_3d:
        title = (
            "CT Isosurface (Not a Segmentation) — LPS mm"
            if mesh_mode == "ct_isosurface"
            else "3D Anatomical Reconstruction — LPS mm"
        )
        fig_3d = build_3d_meshes_figure(
            meshes,
            visible_structures=visible_structures,
            opacity=opacity,
            camera_reset_id=st.session_state["camera_reset_id"],
            title=title,
        )
        st.plotly_chart(fig_3d, use_container_width=True, key="plotly_3d_view")

    with col_thumb:
        st.markdown("**Axial CT Reference**")
        ax_count = volume.get_slice_count("axial")
        ax_idx = st.slider(
            "Axial slice",
            min_value=0,
            max_value=max(0, ax_count - 1),
            value=ax_count // 2,
            key="thumb_axial_idx",
        )
        aligned_mask: Volume | None = st.session_state.get("aligned_mask_vol")
        label_map: dict[int, str] = st.session_state.get("label_map", {})
        sv = volume.get_slice("axial", ax_idx)
        mask_slice = aligned_mask.get_slice("axial", ax_idx).image if aligned_mask is not None else None
        if volume.metadata.get("hu_plausible", True):
            thumb_level, thumb_width = 40.0, 400.0
        else:
            vmin = float(np.nanmin(volume.array))
            vmax = float(np.nanmax(volume.array))
            thumb_level = (vmin + vmax) / 2.0
            thumb_width = max(1.0, vmax - vmin)
        fig_thumb = build_slice_figure(
            sv,
            window_level=thumb_level,
            window_width=thumb_width,
            title=f"Axial {ax_idx}/{ax_count - 1}",
            mask_slice=mask_slice,
            mask_label_names=label_map,
            height=470,
        )
        st.plotly_chart(fig_thumb, use_container_width=True, key="plotly_3d_axial_thumb")

    st.subheader("Structure Measurements (Physical mm / mL)")
    stats_rows: list[dict[str, Any]] = []
    for name, st_dict in meshes_stats.items():
        stats_rows.append(
            {
                "Structure": name,
                "Provenance": st_dict.get("provenance", "Mask / CT"),
                "Volume (mL)": st_dict["volume_ml"],
                "Surface Area (mm²)": st_dict["surface_area_mm2"],
                "Vertices": st_dict["vertices"],
                "Faces": st_dict["faces"],
                "Watertight": "Yes" if st_dict["is_watertight"] else "No",
                "Bounding Box (mm)": " × ".join(str(x) for x in st_dict["bbox_size_mm"]),
            }
        )
    st.dataframe(stats_rows, use_container_width=True, hide_index=True)

    timings: dict[str, float] = st.session_state.get("stage_timings", {})
    if timings:
        stage1_label = "TotalSegmentator" if "totalseg_inference_s" in timings else "validate/prepare"
        stage1_val = timings.get("totalseg_inference_s", timings.get("validate_mask_s", 0.0))
        st.caption(
            f"Pipeline timings — {stage1_label}: {stage1_val:.2f}s | "
            f"meshing: {timings.get('mesh_extraction_s', 0):.2f}s | "
            f"export prep: {timings.get('stats_and_export_prep_s', 0):.2f}s | "
            f"total: {timings.get('total_s', 0):.2f}s"
        )

    with st.expander("Verification", expanded=False):
        in_name = st.session_state.get("input_filename") or volume.metadata.get("filename") or "Session Volume"
        in_hash = st.session_state.get("input_sha256") or "N/A"
        st.markdown(f"**Input CT file:** `{in_name}`  \n**Input SHA-256:** `{in_hash}`")
        if st.session_state.get("mask_filename_used"):
            st.markdown(
                f"**Mask file:** `{st.session_state['mask_filename_used']}`  \n"
                f"**Mask SHA-256:** `{st.session_state.get('mask_sha256', 'N/A')}`"
            )
        ver_rows: list[dict[str, Any]] = []
        for name, st_dict in meshes_stats.items():
            ratio = st_dict.get("voxel_vs_mesh_ratio")
            ver_rows.append(
                {
                    "Structure": name,
                    "Voxel Count": st_dict.get("voxel_count", "—"),
                    "Voxel Volume (mm³)": st_dict.get("voxel_volume_mm3", "—"),
                    "Voxel Volume (mL)": st_dict.get("voxel_volume_ml", "—"),
                    "Mesh Volume (mm³)": st_dict.get("volume_mm3", "—"),
                    "Mesh Volume (mL)": st_dict.get("volume_ml", "—"),
                    "Mesh / Voxel Ratio": f"{ratio:.4f}" if ratio is not None else "N/A (non-watertight)",
                }
            )
        st.dataframe(ver_rows, use_container_width=True, hide_index=True)
        hu_cand = st.session_state.get("hu_candidates")
        if hu_cand:
            st.markdown(
                f"**HU >= {hu_cand['hu_threshold']:.0f} threshold check within kidney mask (NOT stone detection):** "
                f"`{hu_cand['candidate_voxels']}` candidate voxel(s) across `{hu_cand['num_components']}` component(s) "
                f"(kidney HU max = `{hu_cand['kidney_hu_max']}` HU)."
            )

    st.subheader("Export 3D Models & Metadata")
    export_cache: dict[str, Any] = st.session_state["export_cache"]

    dl_cols = st.columns(4)
    with dl_cols[0]:
        st.download_button(
            "Download All STLs (.zip)",
            data=export_cache["zip_stl"],
            file_name="surgitwin_structures_stl.zip",
            mime="application/zip",
            use_container_width=True,
        )
    with dl_cols[1]:
        st.download_button(
            "Download Scene (.glb)",
            data=export_cache["scene_glb"],
            file_name="surgitwin_scene.glb",
            mime="model/gltf-binary",
            use_container_width=True,
        )
    with dl_cols[2]:
        st.download_button(
            "Download Scene (.obj)",
            data=export_cache["scene_obj"],
            file_name="surgitwin_scene.obj",
            mime="text/plain",
            use_container_width=True,
        )
    with dl_cols[3]:
        st.download_button(
            "Download Metadata (.json)",
            data=export_cache["metadata_json"],
            file_name="surgitwin_metadata.json",
            mime="application/json",
            use_container_width=True,
        )

    per_stl: dict[str, bytes] = export_cache["per_stl"]
    if per_stl:
        st.markdown("**Per-structure STL downloads**")
        stl_cols = st.columns(min(4, len(per_stl)))
        for idx, (name, stl_bytes) in enumerate(per_stl.items()):
            with stl_cols[idx % len(stl_cols)]:
                st.download_button(
                    f"Download {name}.stl",
                    data=stl_bytes,
                    file_name=f"{name}.stl",
                    mime="application/octet-stream",
                    use_container_width=True,
                    key=f"dl_stl_{name}",
                )


BACKEND_START_COMMAND = """cd "D:\\Srujana AI final\\team_m1"
.\\.venv\\Scripts\\Activate.ps1
$env:DATABASE_URL = "sqlite:///./surgitwin.db"
$env:STORAGE_ROOT = "./data/studies"
$env:API_KEYS = "svc-key:service,doc-key:doctor"
uvicorn backend.app.main:app --reload"""

PROVENANCE_SELECT_OPTIONS: dict[str, str | None] = {
    "Select mask provenance...": None,
    "Reference annotation (e.g. KiTS23)": "expert_annotation",
    "AI model output (e.g. TotalSegmentator)": "ai_generated",
    "Manually corrected": "manually_corrected",
    "Synthetic ground truth": "synthetic_ground_truth",
}

PROVENANCE_SOURCE_LABELS: dict[str, str] = {
    "expert_annotation": "expert annotation",
    "ai_generated": "TotalSegmentator AI",
    "manually_corrected": "manually corrected mask",
    "synthetic_ground_truth": "synthetic ground truth",
}


def _is_loaded_kits_sample() -> bool:
    """Return True only when the active CT volume is the bundled KiTS23 sample case."""
    src_key = st.session_state.get("loaded_source_key")
    return isinstance(src_key, tuple) and len(src_key) >= 1 and src_key[0] == "sample"


def _build_default_source_description(
    is_kits_sample: bool,
    chosen_provenance: str | None,
    use_totalseg: bool,
) -> str:
    """Build a clean, readable source_description without raw widget or file-picker fragments."""
    if chosen_provenance in PROVENANCE_SOURCE_LABELS:
        mask_source = PROVENANCE_SOURCE_LABELS[chosen_provenance]
    elif use_totalseg:
        mask_source = "TotalSegmentator AI"
    else:
        mask_source = "uploaded segmentation mask"
    if is_kits_sample:
        return f"KiTS23 case_00064 sample via SurgiTwin Console; mask source: {mask_source}"
    return f"Uploaded CT via SurgiTwin Console; mask source: {mask_source}"


def _resolve_label_map_for_volume(
    aligned_mask: Volume,
    preset_name: str,
    use_totalseg: bool,
) -> dict[int, str]:
    """Resolve explicit label map dictionary matching the active segmentation mode."""
    existing = st.session_state.get("label_map")
    if isinstance(existing, dict) and existing:
        return dict(existing)
    if use_totalseg:
        return dict(TOTALSEGMENTATOR_LABELS)
    preset = LABEL_PRESETS.get(preset_name)
    if preset is not None:
        return dict(preset)
    unique_ids = set(np.unique(aligned_mask.array.astype(np.int32)).tolist())
    unique_ids.discard(0)
    if unique_ids and unique_ids.issubset({1, 2, 3}):
        return dict(KITS23_LABELS)
    return dict(TOTALSEGMENTATOR_LABELS)


def _fetch_backend_status(base_url: str, api_key: str) -> dict[str, Any]:
    """Run fast non-blocking health and patient count check for the top status strip."""
    probe = BackendLink(base_url=base_url, api_key=api_key, timeout_s=1.5)
    health_res = probe.health()
    if not health_res.ok:
        return {
            "online": False,
            "health": health_res,
            "patients": [],
            "patient_error": health_res.error,
        }
    patients_res = probe.list_patients()
    if patients_res.ok and isinstance(patients_res.data, list):
        return {
            "online": True,
            "health": health_res,
            "patients": patients_res.data,
            "patient_error": "",
        }
    return {
        "online": True,
        "health": health_res,
        "patients": [],
        "patient_error": patients_res.error,
    }


def _render_backend_status_strip(status_info: dict[str, Any]) -> None:
    """Render top status bar showing Backend ONLINE/OFFLINE and patient count."""
    if status_info["online"]:
        if status_info["patient_error"]:
            st.warning(f"Backend: ONLINE (patient list unavailable: {status_info['patient_error']})")
        else:
            count = len(status_info["patients"])
            st.success(f"Backend: ONLINE — {count} patient(s)")
    else:
        st.warning("Backend: OFFLINE — local 3D reconstruction, CT viewer, and exports remain available.")


def _render_simulator_link_tab(
    volume: Volume | None,
    ui_opts: dict[str, Any],
    status_info: dict[str, Any],
) -> None:
    """Render Simulator Link tab for publishing packages, listing patients/models, and reports."""
    link = BackendLink(base_url=ui_opts["backend_url"], api_key=ui_opts["backend_api_key"], timeout_s=10.0)

    if not status_info["online"]:
        st.error(
            "Simulator backend is currently OFFLINE "
            f"({status_info['health'].error or 'unreachable'}). "
            "Start Member 1's FastAPI server in PowerShell:"
        )
        st.code(BACKEND_START_COMMAND, language="powershell")
        st.info("You can still use the 3D Model, CT Viewer, and Metadata tabs locally while offline.")

    # --- (a) Publish to simulator ---
    st.subheader("Publish 3D Package to Simulator")

    aligned_mask: Volume | None = st.session_state.get("aligned_mask_vol")
    if volume is None:
        st.info("Load a CT scan in the sidebar first, then pair it with a segmentation mask to publish.")
    elif aligned_mask is None and ui_opts.get("mask_bytes") is None:
        st.info("Upload a segmentation mask (or enable TotalSegmentator) and click 'Generate 3D Model' before publishing.")

    c1, c2 = st.columns(2)
    with c1:
        patient_id = st.text_input(
            "Patient ID (pseudonym)",
            value="ST-K064",
            key="sim_patient_id",
            help="Must match ^ST-[A-Z0-9][A-Z0-9-]{0,30}$ (e.g. ST-K064).",
        )
    with c2:
        study_id = st.text_input(
            "Study ID",
            value="STUDY-K064",
            key="sim_study_id",
            help="Must match ^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$ (e.g. STUDY-K064).",
        )

    c3, c4 = st.columns(2)
    with c3:
        provenance_choice = st.selectbox(
            "Mask provenance (required)",
            options=list(PROVENANCE_SELECT_OPTIONS.keys()),
            index=0,
            key="sim_provenance_select",
        )
    with c4:
        chosen_prov_for_desc = PROVENANCE_SELECT_OPTIONS.get(provenance_choice)
        default_source_desc = _build_default_source_description(
            is_kits_sample=_is_loaded_kits_sample(),
            chosen_provenance=chosen_prov_for_desc,
            use_totalseg=bool(ui_opts.get("use_totalseg", False)),
        )
        last_auto_desc = st.session_state.get("sim_source_desc_auto")
        cur_source_desc = st.session_state.get("sim_source_desc")
        if cur_source_desc is None or cur_source_desc == last_auto_desc:
            st.session_state["sim_source_desc"] = default_source_desc
            st.session_state["sim_source_desc_auto"] = default_source_desc
        source_desc = st.text_input(
            "Source description",
            key="sim_source_desc",
        )

    sim_insert_stone = st.checkbox(
        "Insert synthetic test stone into kidney model (demo / simulation only)",
        value=bool(ui_opts.get("insert_synthetic_stone", False)),
        key="sim_insert_synthetic_stone",
    )
    if sim_insert_stone:
        st.error(
            "WARNING: A SYNTHETIC stone will be inserted for simulation/demo only. "
            "metadata.json will set is_synthetic=true and include data_warning."
        )

    sim_add_centerlines = st.checkbox(
        "Add GENERIC placeholder collecting system (required for scope navigation)",
        value=True,
        key="sim_add_generic_centerlines",
        help="Placeholder anatomy, NOT from the CT",
    )
    st.caption("Placeholder anatomy, NOT from the CT")

    sc1, sc2 = st.columns(2)
    with sc1:
        sim_stone_calyx_label = st.selectbox(
            "Stone location",
            options=["Auto", "Upper", "Middle", "Lower"],
            index=0,
            key="sim_stone_calyx",
            disabled=not sim_insert_stone,
            help="Target calyx for synthetic stone placement (Auto picks deterministically from Study ID).",
        )
    with sc2:
        sim_stone_seed_raw = st.text_input(
            "Stone seed (optional)",
            value="",
            key="sim_stone_seed",
            disabled=not sim_insert_stone,
            placeholder="Auto from Study ID",
        )

    oc1, oc2 = st.columns(2)
    with oc1:
        sim_include_tumor = st.checkbox(
            "Include tumour",
            value=True,
            key="sim_include_tumor",
        )
    with oc2:
        sim_include_cyst = st.checkbox(
            "Include cyst",
            value=True,
            key="sim_include_cyst",
        )

    radiology_report_text: str | None = None
    if SHOW_RADIOLOGY_REPORT_UI:
        st.markdown("**Radiology report (optional)**")
        st.warning(
            "Do NOT include real patient names, dates of birth, MRNs, or other identifying details."
        )
        report_pdf_file = st.file_uploader(
            "Extract text from radiology PDF (optional — extracted locally; PDF is never uploaded)",
            type=["pdf"],
            key="sim_report_pdf_upload",
        )
        if report_pdf_file is not None:
            pdf_sig = (report_pdf_file.name, report_pdf_file.size)
            if st.session_state.get("sim_report_pdf_sig") != pdf_sig:
                try:
                    extracted_txt, was_trunc = extract_pdf_text(report_pdf_file.getvalue())
                    st.session_state["sim_radiology_report_text"] = extracted_txt
                    st.session_state["sim_report_pdf_sig"] = pdf_sig
                    st.session_state["sim_report_pdf_truncated"] = was_trunc
                    st.session_state["sim_report_pdf_err"] = ""
                except Exception as exc:
                    st.session_state["sim_report_pdf_err"] = f"Could not extract text from PDF: {exc}"
            if st.session_state.get("sim_report_pdf_err"):
                st.error(st.session_state["sim_report_pdf_err"])
            else:
                st.info(
                    "Extracted text from PDF locally for confirmation below. "
                    "Only this text is sent to the backend (never the PDF file)."
                )
                if st.session_state.get("sim_report_pdf_truncated"):
                    st.warning(f"Extracted PDF text was truncated to {MAX_RADIOLOGY_REPORT_CHARS:,} characters.")

        radiology_report_text = st.text_area(
            "Radiology report",
            max_chars=MAX_RADIOLOGY_REPORT_CHARS,
            height=120,
            key="sim_radiology_report_text",
            placeholder="Optional anonymized radiology report text (max 20,000 characters)...",
        )

    publish_disabled = (volume is None) or (aligned_mask is None and ui_opts.get("mask_bytes") is None)
    if st.button(
        "Build package and publish",
        type="primary",
        disabled=publish_disabled,
        key="sim_publish_btn",
    ):
        ok_p, err_p = validate_patient_id(patient_id)
        ok_s, err_s = validate_study_id(study_id)
        chosen_provenance = PROVENANCE_SELECT_OPTIONS.get(provenance_choice)
        parsed_stone_seed: int | None = None
        seed_parse_err: str | None = None
        seed_text = (sim_stone_seed_raw or "").strip()
        if seed_text:
            try:
                parsed_stone_seed = int(seed_text)
            except ValueError:
                seed_parse_err = "Stone seed must be a valid integer (or leave blank for Auto)."
        if not ok_p:
            st.error(err_p)
        elif not ok_s:
            st.error(err_s)
        elif chosen_provenance is None:
            st.error("Select the mask provenance explicitly before publishing.")
        elif seed_parse_err:
            st.error(seed_parse_err)
        elif volume is None:
            st.error("Load a CT volume before publishing.")
        else:
            try:
                with tempfile.TemporaryDirectory() as tmp_dir:
                    mask_to_build = aligned_mask
                    inferred_labels: dict[int, str] | None = None
                    if mask_to_build is None and ui_opts.get("mask_bytes") is not None:
                        mask_name = Path(ui_opts.get("mask_filename") or "mask.nii.gz").name
                        tmp_mask_path = Path(tmp_dir) / mask_name
                        tmp_mask_path.write_bytes(ui_opts["mask_bytes"])
                        mask_to_build, _notices, inferred_labels = load_and_align_mask(
                            tmp_mask_path,
                            volume,
                            label_names=LABEL_PRESETS.get(ui_opts["label_preset_name"]),
                        )
                    if mask_to_build is None:
                        st.error("No aligned segmentation mask is available.")
                    else:
                        label_map = (
                            dict(inferred_labels)
                            if inferred_labels
                            else _resolve_label_map_for_volume(
                                mask_to_build,
                                ui_opts["label_preset_name"],
                                bool(ui_opts["use_totalseg"]),
                            )
                        )
                        pkg_out_dir = Path(tmp_dir) / "pkg"
                        pkg = build_patient_model_package(
                            volume=volume,
                            labelmap_volume=mask_to_build,
                            label_names=label_map,
                            out_dir=pkg_out_dir,
                            patient_id=patient_id.strip(),
                            study_id=study_id.strip(),
                            source_description=source_desc.strip(),
                            provenance_for_labels=chosen_provenance,
                            insert_synthetic_stone=bool(sim_insert_stone),
                            add_generic_centerlines=bool(sim_add_centerlines),
                            smoothing_iters=int(ui_opts["smoothing_iters"]),
                            decimate_ratio=float(ui_opts["decimate_ratio"]),
                            stone_calyx=sim_stone_calyx_label.lower(),
                            stone_seed=parsed_stone_seed,
                            include_tumor=bool(sim_include_tumor),
                            include_cyst=bool(sim_include_cyst),
                        )
                        for notice in pkg["metadata"].get("alignment_notices", []):
                            if "centerlines skipped" in notice.lower() or "outside the kidney mask" in notice.lower():
                                st.warning(notice)
                        schema_errs = validate_package_metadata(pkg["metadata"])
                        if schema_errs:
                            st.error("Schema validation failed; upload refused:\n- " + "\n- ".join(schema_errs[:10]))
                        else:
                            zip_bytes = zip_package_directory(pkg["output_dir"])
                            ensure_res = link.ensure_patient_and_study(
                                patient_id.strip(),
                                study_id.strip(),
                                radiology_report=radiology_report_text,
                            )
                            if not ensure_res.ok:
                                st.error(f"Could not register patient/study: {ensure_res.error}")
                            else:
                                up_res = link.upload_model_zip(study_id.strip(), zip_bytes)
                                if not up_res.ok:
                                    st.error(f"Model upload failed: {up_res.error}")
                                else:
                                    st.session_state["sim_last_published"] = up_res.data
                                    st.session_state.pop("sim_patients_list", None)
                                    st.success(
                                        "Package built, schema-validated, and published to simulator! "
                                        "Open the Unity simulator, go to the patient list and press Refresh."
                                    )
            except Exception as exc:
                st.error(f"Package build/publish failed: {exc}")

    last_pub = st.session_state.get("sim_last_published")
    if isinstance(last_pub, dict) and last_pub.get("model_id"):
        st.markdown(f"**Published Model ID:** `{last_pub['model_id']}` (Study `{last_pub.get('study_id', '')}`, Patient `{last_pub.get('patient_id', '')}`)")
        st.info("Open the Unity simulator, go to the patient list and press Refresh.")
        files = last_pub.get("files") or []
        if files:
            rows = [
                {
                    "File": f.get("name", ""),
                    "Bytes": f.get("bytes", 0),
                    "Download Link": f"{link.base_url}{f.get('url', '')}",
                }
                for f in files
            ]
            st.dataframe(rows, use_container_width=True, hide_index=True)

    # --- (b) Patients and models ---
    st.divider()
    st.subheader("Patients and Models on Backend")
    refresh_clicked = st.button("Refresh", key="sim_refresh_patients")

    patients_list = st.session_state.get("sim_patients_list")
    if refresh_clicked:
        if status_info["online"]:
            p_res = link.list_patients()
            if p_res.ok and isinstance(p_res.data, list):
                patients_list = p_res.data
                st.session_state["sim_patients_list"] = patients_list
            elif not p_res.ok:
                st.error(f"Failed to fetch patients: {p_res.error}")
                patients_list = []
        else:
            st.error("Cannot refresh while backend is offline.")
            patients_list = []
    elif patients_list is None:
        patients_list = list(status_info["patients"]) if status_info["online"] else []
        if patients_list:
            st.session_state["sim_patients_list"] = patients_list

    if patients_list:
        table_rows: list[dict[str, Any]] = []
        for pt in patients_list:
            pid = pt.get("patient_id", "")
            studies = pt.get("studies") or []
            if not studies:
                table_rows.append(
                    {
                        "patient_id": pid,
                        "study_id": "—",
                        "study_status": "—",
                        "model_status": "none",
                        "model_id": "—",
                        "is_synthetic": "—",
                        "files": 0,
                    }
                )
                continue
            for st_row in studies:
                sid = st_row.get("study_id", "")
                m_status = st_row.get("model_status", "")
                model_id = "—"
                is_synth: Any = "—"
                file_count = 0
                if m_status == "ready" and sid:
                    m_res = link.get_model(sid)
                    if m_res.ok and isinstance(m_res.data, dict):
                        model_id = m_res.data.get("model_id", "—")
                        is_synth = m_res.data.get("is_synthetic", False)
                        file_count = len(m_res.data.get("files") or [])
                table_rows.append(
                    {
                        "patient_id": pid,
                        "study_id": sid,
                        "study_status": st_row.get("status", ""),
                        "model_status": m_status,
                        "model_id": model_id,
                        "is_synthetic": is_synth,
                        "files": file_count,
                    }
                )
        st.dataframe(table_rows, use_container_width=True, hide_index=True)
    elif status_info["online"]:
        st.caption("No patients registered on the backend yet.")

    # --- (c) Session report ---
    st.divider()
    st.subheader("Simulation Session Report")
    session_id_input = st.text_input(
        "Session ID",
        value="",
        placeholder="SESSION-...",
        key="sim_session_id",
    )
    if st.button("Fetch session report", key="sim_fetch_report_btn"):
        rep_res: LinkResponse = link.get_session_report_pdf(session_id_input)
        if not rep_res.ok:
            st.error(f"Could not fetch report: {rep_res.error}")
        elif isinstance(rep_res.data, dict):
            st.session_state["sim_last_report"] = rep_res.data

    last_rep = st.session_state.get("sim_last_report")
    if isinstance(last_rep, dict) and isinstance(last_rep.get("report"), dict):
        rep = last_rep["report"]
        summary = rep.get("summary") or {}
        st.markdown(
            f"**Report:** `{rep.get('report_id', '')}` | "
            f"**Session:** `{rep.get('session_id', '')}` | "
            f"**Study:** `{rep.get('study_id', '')}` | "
            f"**Procedure:** `{rep.get('procedure', '')}`"
        )
        if summary:
            metric_items = list(summary.items())[:8]
            cols = st.columns(min(4, max(1, len(metric_items))))
            for idx, (k, v) in enumerate(metric_items):
                cols[idx % len(cols)].metric(str(k), str(v))
        pdf_bytes = last_rep.get("pdf_bytes")
        if isinstance(pdf_bytes, (bytes, bytearray)) and pdf_bytes:
            st.download_button(
                "Download session report PDF",
                data=bytes(pdf_bytes),
                file_name=f"{rep.get('report_id', 'session_report')}.pdf",
                mime="application/pdf",
                key="sim_download_report_pdf",
            )


def main() -> None:
    """Run SurgiTwin Console Streamlit application."""
    st.set_page_config(
        page_title="SurgiTwin – 3D Medical Reconstruction",
        layout="wide",
        initial_sidebar_state="expanded",
    )
    _inject_css()

    st.markdown('<div class="surgitwin-title">SurgiTwin Console – 3D Medical Reconstruction</div>', unsafe_allow_html=True)
    st.markdown(
        '<div class="surgitwin-subtitle">Metric 3D anatomical reconstruction from real DICOM &amp; NIfTI CT volumes</div>',
        unsafe_allow_html=True,
    )

    ui_opts = _render_sidebar()
    status_info = _fetch_backend_status(ui_opts["backend_url"], ui_opts["backend_api_key"])
    _render_backend_status_strip(status_info)

    volume: Volume | None = st.session_state.get("volume")

    if ui_opts["generate_clicked"] and volume is not None:
        try:
            with st.spinner("Building 3D reconstruction..."):
                _run_3d_pipeline(
                    volume=volume,
                    mask_bytes=ui_opts["mask_bytes"],
                    mask_filename=ui_opts["mask_filename"],
                    label_preset_name=ui_opts["label_preset_name"],
                    use_totalseg=ui_opts["use_totalseg"],
                    insert_synthetic_stone=ui_opts["insert_synthetic_stone"],
                    smoothing_iters=ui_opts["smoothing_iters"],
                    decimate_ratio=ui_opts["decimate_ratio"],
                    iso_threshold_hu=ui_opts["iso_threshold_hu"],
                    iso_step=ui_opts["iso_step"],
                )
        except Exception as exc:
            _clear_mesh_state()
            st.error(f"3D reconstruction failed: {exc}")

    _render_flow_bar(
        has_volume=(volume is not None),
        has_mask_or_ai=(ui_opts["mask_bytes"] is not None or ui_opts["use_totalseg"]),
        has_meshes=bool(st.session_state.get("meshes")),
    )

    tab_3d, tab_ct, tab_meta, tab_sim = st.tabs(["3D Model", "CT Viewer", "Metadata", "Simulator Link"])
    with tab_3d:
        _render_3d_tab(volume)
    with tab_ct:
        _render_ct_viewer(volume)
    with tab_meta:
        _render_metadata_tab(volume)
    with tab_sim:
        _render_simulator_link_tab(volume, ui_opts, status_info)

    st.markdown(
        '<div class="surgitwin-footer">Research prototype – not for clinical use.</div>',
        unsafe_allow_html=True,
    )


if __name__ == "__main__":
    main()
