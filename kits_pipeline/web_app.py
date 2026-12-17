"""SurgiTwin Web Console (FastAPI) serving the unified HTML UI on port 8501."""

from __future__ import annotations

from dataclasses import dataclass, field
import datetime as dt
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading
import time
from typing import Any

from fastapi import Body, FastAPI, File, Form, HTTPException, Query, UploadFile
from fastapi.responses import FileResponse, HTMLResponse, JSONResponse, Response
import numpy as np
from PIL import Image
import trimesh

from core.backend_link import (
    BackendLink,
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
from core.report_export import build_docx, build_xlsx
from core.segmentation import is_totalsegmentator_available, load_and_align_mask, run_totalsegmentator
from core.stone_insertion import (
    ASSUMED_STONE_DENSITY_LABEL,
    SYNTHETIC_STONE_PROVENANCE,
    find_stone_candidates_hu,
    generate_synthetic_stone_inside_mesh,
)
from core.volume import Volume

KITS_ROOT = Path(__file__).resolve().parent
REPO_ROOT = KITS_ROOT.parent
WEB_UI_DIR = KITS_ROOT / "web_ui"
INDEX_HTML_PATH = WEB_UI_DIR / "index.html"
OUTPUTS_DIR = KITS_ROOT / "data" / "outputs"
SETTINGS_PATH = OUTPUTS_DIR / "ui_settings.json"
SAMPLE_DIR = KITS_ROOT / "data" / "sample" / "kits23_case_00064"
SAMPLE_CT_PATH = SAMPLE_DIR / "imaging.nii.gz"
SAMPLE_MASK_PATH = SAMPLE_DIR / "segmentation.nii.gz"
UNITY_EXE_PATH = REPO_ROOT / "Build" / "SurgiTwin" / "SurgiTwin.exe"

DEFAULT_SETTINGS: dict[str, Any] = {
    "name": "Dr. Aarav Mehta",
    "role": "Consultant Urologist",
    "org": "City General Hospital",
    "mail": "a.mehta@hospital.org",
    "backend_url": os.environ.get("SURGITWIN_BACKEND_URL", "http://127.0.0.1:8000"),
    "backend_api_key": os.environ.get("SURGITWIN_API_KEY", "svc-key"),
    "J": 1.0,
    "Hz": 10,
    "hints": True,
    "q": 2,
    "to": 30,
    "theme": "dark",
}

LABEL_PRESETS: dict[str, dict[int, str] | None] = {
    "auto": None,
    "kits23": KITS23_LABELS,
    "totalseg": TOTALSEGMENTATOR_LABELS,
    "numeric": {},
}

PROVENANCE_VALID = {
    "expert_annotation",
    "ai_generated",
    "manually_corrected",
    "synthetic_ground_truth",
}


def _load_settings() -> dict[str, Any]:
    cfg = dict(DEFAULT_SETTINGS)
    try:
        if SETTINGS_PATH.is_file():
            raw = json.loads(SETTINGS_PATH.read_text(encoding="utf-8"))
            if isinstance(raw, dict):
                cfg.update({k: raw[k] for k in DEFAULT_SETTINGS if k in raw})
    except Exception:
        pass
    return cfg


def _save_settings(cfg: dict[str, Any]) -> None:
    OUTPUTS_DIR.mkdir(parents=True, exist_ok=True)
    SETTINGS_PATH.write_text(json.dumps(cfg, indent=2), encoding="utf-8")


@dataclass
class ConsoleState:
    settings: dict[str, Any] = field(default_factory=_load_settings)
    volume: Volume | None = None
    mask_bytes: bytes | None = None
    mask_filename: str | None = None
    aligned_mask: Volume | None = None
    label_map: dict[int, str] = field(default_factory=dict)
    meshes: dict[str, trimesh.Trimesh] = field(default_factory=dict)
    meshes_stats: dict[str, dict[str, Any]] = field(default_factory=dict)
    export_cache: dict[str, Any] = field(default_factory=dict)
    mesh_mode: str = "none"
    source_name: str = ""
    source_sha256: str = ""
    notices: list[str] = field(default_factory=list)
    timings: dict[str, float] = field(default_factory=dict)
    hu_candidates: dict[str, Any] | None = None
    last_published: dict[str, Any] | None = None
    activity: list[list[str]] = field(default_factory=list)
    last_recon_opts: dict[str, Any] = field(
        default_factory=lambda: {
            "seg_mode": "auto_mask",
            "label_preset": "auto",
            "smoothing_iters": 10,
            "decimate_ratio": 0.5,
            "iso_threshold_hu": 300.0,
            "iso_step": 2,
            "insert_synthetic_stone": False,
            "stone_calyx": "auto",
            "stone_seed": None,
            "include_tumor": True,
            "include_cyst": True,
        }
    )

    def push_activity(self, label: str) -> None:
        stamp = dt.datetime.now().strftime("%H:%M:%S")
        self.activity.insert(0, [label, stamp])
        del self.activity[20:]


STATE = ConsoleState()
_LOCK = threading.RLock()


def _link() -> BackendLink:
    return BackendLink(
        base_url=str(STATE.settings.get("backend_url") or "http://127.0.0.1:8000"),
        api_key=str(STATE.settings.get("backend_api_key") or "svc-key"),
        timeout_s=12.0,
    )


def _clear_recon() -> None:
    STATE.aligned_mask = None
    STATE.label_map = {}
    STATE.meshes = {}
    STATE.meshes_stats = {}
    STATE.export_cache = {}
    STATE.mesh_mode = "none"
    STATE.notices = []
    STATE.timings = {}
    STATE.hu_candidates = None


def _run_reconstruction(opts: dict[str, Any] | None = None) -> dict[str, Any]:
    """Run 3D surface extraction, metrics, and export prep on STATE.volume."""
    if STATE.volume is None:
        raise ValueError("No CT volume loaded.")

    cfg = {**STATE.last_recon_opts, **(opts or {})}
    STATE.last_recon_opts = cfg

    volume = STATE.volume
    seg_mode = str(cfg.get("seg_mode") or "auto_mask")
    label_preset_key = str(cfg.get("label_preset") or "auto")
    preset = LABEL_PRESETS.get(label_preset_key, None)
    smoothing_iters = max(0, min(30, int(cfg.get("smoothing_iters", 10))))
    decimate_ratio = max(0.0, min(0.9, float(cfg.get("decimate_ratio", 0.5))))
    iso_hu = float(cfg.get("iso_threshold_hu", 300.0))
    iso_step = max(1, min(4, int(cfg.get("iso_step", 2))))
    insert_stone = bool(cfg.get("insert_synthetic_stone", False))
    stone_calyx = str(cfg.get("stone_calyx") or "auto").lower()
    stone_seed = cfg.get("stone_seed")
    include_tumor = bool(cfg.get("include_tumor", True))
    include_cyst = bool(cfg.get("include_cyst", True))

    timings: dict[str, float] = {}
    aligned_mask: Volume | None = None
    notices: list[str] = []
    label_map: dict[int, str] = {}

    if STATE.mask_bytes is not None and STATE.mask_filename and seg_mode != "threshold":
        t0 = time.perf_counter()
        with tempfile.TemporaryDirectory() as tmpdir:
            mpath = Path(tmpdir) / Path(STATE.mask_filename).name
            mpath.write_bytes(STATE.mask_bytes)
            aligned_mask, notices, label_map = load_and_align_mask(
                mpath, reference_volume=volume, label_names=preset
            )
        timings["validate_mask_s"] = round(time.perf_counter() - t0, 3)

        t1 = time.perf_counter()
        meshes, meshes_stats = meshes_from_labelmap(
            aligned_mask,
            label_names=label_map,
            smoothing_iters=smoothing_iters,
            decimate_ratio=decimate_ratio,
        )
        mesh_mode = "segmentation"
        timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)
    elif seg_mode == "totalseg":
        if not is_totalsegmentator_available():
            raise RuntimeError("TotalSegmentator is not installed in kits_pipeline/.venv.")
        t0 = time.perf_counter()
        aligned_mask, label_map, notices = run_totalsegmentator(
            volume,
            task="total",
            roi_subset=("kidney_left", "kidney_right"),
            fast=True,
            device="cpu",
        )
        timings["totalseg_inference_s"] = round(time.perf_counter() - t0, 3)
        t1 = time.perf_counter()
        meshes, meshes_stats = meshes_from_labelmap(
            aligned_mask,
            label_names=label_map,
            smoothing_iters=smoothing_iters,
            decimate_ratio=decimate_ratio,
        )
        mesh_mode = "segmentation"
        timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)
    else:
        t1 = time.perf_counter()
        iso_name = f"ct_isosurface_{int(round(iso_hu))}hu"
        iso_mesh, iso_stats = mesh_from_ct_threshold(
            volume,
            hu_threshold=iso_hu,
            step=iso_step,
            smoothing_iters=smoothing_iters,
            decimate_ratio=decimate_ratio,
        )
        iso_stats["provenance"] = "CT isosurface (not a segmentation)"
        meshes = {iso_name: iso_mesh}
        meshes_stats = {iso_name: iso_stats}
        mesh_mode = "ct_isosurface"
        timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)

    if not include_tumor:
        for k in [n for n in list(meshes) if "tumor" in n.lower() or "tumour" in n.lower()]:
            meshes.pop(k, None)
            meshes_stats.pop(k, None)
    if not include_cyst:
        for k in [n for n in list(meshes) if "cyst" in n.lower()]:
            meshes.pop(k, None)
            meshes_stats.pop(k, None)

    if not meshes:
        raise ValueError("No valid 3D surfaces could be extracted from the CT/mask.")

    if insert_stone and aligned_mask is not None:
        left_target = meshes.get("kidney_left") or meshes.get("kidney_right") or meshes.get("kidney")
        if left_target is not None:
            stone_mesh, stone_info = generate_synthetic_stone_inside_mesh(
                left_target,
                diameter_units=8.0,
                unit_scale_to_mm=1.0,
                seed=int(stone_seed) if stone_seed not in (None, "") else 42,
                medial_low_x=True,
            )
            _ = stone_calyx
            stone_key = "stone_001 (SYNTHETIC)"
            meshes[stone_key] = stone_mesh
            meshes_stats[stone_key] = {
                "vertices": stone_info["vertices"],
                "faces": stone_info["faces"],
                "surface_area_mm2": round(float(stone_mesh.area), 2),
                "volume_mm3": stone_info["volume_mm3"],
                "volume_ml": stone_info["volume_ml"],
                "is_watertight": stone_info["watertight"],
                "bbox_size_mm": [round(float(x), 2) for x in (stone_mesh.bounds[1] - stone_mesh.bounds[0])],
                "synthetic": True,
                "provenance": SYNTHETIC_STONE_PROVENANCE,
                "diameter_mm": stone_info["diameter_mm"],
                "assumed_density_label": ASSUMED_STONE_DENSITY_LABEL,
            }

    hu_candidates = None
    if aligned_mask is not None:
        kidney_ids = tuple(k for k, v in label_map.items() if v in ("kidney", "kidney_left", "kidney_right"))
        if kidney_ids:
            hu_candidates = find_stone_candidates_hu(volume, aligned_mask, hu_threshold=300.0, kidney_label_ids=kidney_ids)

    t2 = time.perf_counter()
    export_colors = {
        name: (get_structure_color("stone") if "synthetic" in name.lower() else get_structure_color(name, idx))
        for idx, name in enumerate(meshes)
    }
    export_cache: dict[str, Any] = {
        "per_stl": {name: export_mesh(m, "stl", name=name, color=export_colors[name]) for name, m in meshes.items()},
        "zip_stl": export_scene(meshes, "stl", colors=export_colors),
        "scene_obj": export_scene(meshes, "obj", colors=export_colors),
        "scene_glb": export_scene(meshes, "glb", colors=export_colors),
        "metadata_json": export_metadata_json(volume, meshes_stats, label_map=label_map),
    }
    timings["export_prep_s"] = round(time.perf_counter() - t2, 3)
    timings["total_s"] = round(sum(timings.values()), 3)

    STATE.aligned_mask = aligned_mask
    STATE.label_map = label_map
    STATE.meshes = meshes
    STATE.meshes_stats = meshes_stats
    STATE.export_cache = export_cache
    STATE.mesh_mode = mesh_mode
    STATE.notices = notices
    STATE.timings = timings
    STATE.hu_candidates = hu_candidates
    return _active_recon_summary()


def _active_recon_summary() -> dict[str, Any]:
    vol_sum = STATE.volume.summary() if STATE.volume is not None else None
    return {
        "has_volume": STATE.volume is not None,
        "has_mask": STATE.mask_bytes is not None,
        "has_meshes": bool(STATE.meshes),
        "mesh_mode": STATE.mesh_mode,
        "source_name": STATE.source_name,
        "mask_filename": STATE.mask_filename or "",
        "volume_summary": vol_sum,
        "structures": list(STATE.meshes.keys()),
        "stats": STATE.meshes_stats,
        "notices": STATE.notices,
        "timings": STATE.timings,
        "hu_candidates": STATE.hu_candidates,
        "options": STATE.last_recon_opts,
    }


def _mesh_to_web_payload(name: str, mesh: trimesh.Trimesh, color_rgba: tuple[int, int, int, int], stats: dict | None = None, stype: str = "structure") -> dict[str, Any]:
    """Serialize a Trimesh into compact Three.js BufferGeometry arrays (<=18k faces for responsive browser orbit)."""
    m = mesh
    if len(m.faces) > 18000:
        try:
            m = m.simplify_quadric_decimation(face_count=18000)
        except Exception:
            pass
    verts = np.asarray(m.vertices, dtype=np.float32)
    norms = np.asarray(m.vertex_normals, dtype=np.float32)
    faces = np.asarray(m.faces, dtype=np.int32).reshape(-1)
    r, g, b, a = color_rgba
    hex_color = f"#{r:02x}{g:02x}{b:02x}"
    opacity = 0.42 if stype == "kidney" else (0.72 if stype in ("cyst", "tumor") else 1.0)
    return {
        "name": name,
        "type": stype,
        "color": hex_color,
        "opacity": opacity,
        "positions": np.round(verts.reshape(-1), 4).tolist(),
        "normals": np.round(norms.reshape(-1), 4).tolist(),
        "indices": faces.tolist(),
        "stats": stats or {},
    }


def _resolve_model_meshes_from_backend(model_id: str) -> dict[str, Any]:
    link = _link()
    mr = link._request("GET", f"/api/models/{model_id}")
    if not mr.ok or not isinstance(mr.data, dict):
        raise HTTPException(mr.status_code or 502, mr.error or "Failed to load model from backend.")

    model = mr.data
    meta = model.get("metadata") or {}
    structures = meta.get("structures") or []
    meshes_out: list[dict[str, Any]] = []

    for idx, st in enumerate(structures):
        fname = st.get("file")
        sid = st.get("id") or fname or f"structure_{idx}"
        stype = st.get("type") or sid
        if not fname:
            continue
        fres = link.download_model_file(model_id, fname)
        if not fres.ok or not isinstance(fres.data, (bytes, bytearray)):
            continue
        try:
            loaded = trimesh.load(io.BytesIO(bytes(fres.data)), file_type="glb")
            if isinstance(loaded, trimesh.Scene):
                geoms = [g for g in loaded.geometry.values() if isinstance(g, trimesh.Trimesh)]
                if not geoms:
                    continue
                tmesh = trimesh.util.concatenate(geoms) if len(geoms) > 1 else geoms[0]
            elif isinstance(loaded, trimesh.Trimesh):
                tmesh = loaded
            else:
                continue
            # Scale metres -> millimetres centered harmoniously around origin if needed
            tmesh = tmesh.copy()
            tmesh.vertices = tmesh.vertices * 1000.0
            rgba = get_structure_color(stype if stype != "structure" else sid, idx)
            stats = {
                **(st.get("measurements") or {}),
                "provenance": st.get("provenance"),
                "patient_specific": st.get("patient_specific"),
            }
            meshes_out.append(_mesh_to_web_payload(sid, tmesh, rgba, stats=stats, stype=stype))
        except Exception:
            continue

    return {
        "source": "backend",
        "model_id": model_id,
        "patient_id": model.get("patient_id"),
        "study_id": model.get("study_id"),
        "is_synthetic": model.get("is_synthetic"),
        "meshes": meshes_out,
        "limitations": meta.get("limitations") or [],
    }


def _resolve_report_and_events(link: BackendLink, target_id: str) -> tuple[dict[str, Any], list[dict[str, Any]]]:
    """Accept either REPORT-... or SESSION-... ID, generating the report if only a session ID exists."""
    clean = (target_id or "").strip()
    if not clean:
        raise HTTPException(422, "Missing report or session ID.")

    report: dict[str, Any] | None = None
    if clean.startswith("REPORT-"):
        res = link._request("GET", f"/api/reports/{clean}")
        if not res.ok or not isinstance(res.data, dict):
            raise HTTPException(res.status_code or 404, res.error or "Report not found.")
        report = res.data
    else:
        reps = link.list_reports(session_id=clean)
        if reps.ok and isinstance(reps.data, list) and reps.data:
            report = reps.data[0]
        else:
            cr = link.create_report(clean)
            if not cr.ok or not isinstance(cr.data, dict):
                raise HTTPException(cr.status_code or 404, cr.error or "Could not create report for session.")
            report = cr.data

    sid = str(report.get("session_id") or "")
    events: list[dict[str, Any]] = []
    if sid:
        ev_res = link.get_session_events(sid)
        if ev_res.ok and isinstance(ev_res.data, list):
            events = ev_res.data
    return report, events


def _f9_search_dirs() -> list[Path]:
    dirs: list[Path] = []
    env_dir = (os.environ.get("SURGITWIN_F9_LOG_DIR") or "").strip()
    if env_dir:
        dirs.append(Path(env_dir))
    local_low = Path.home() / "AppData" / "LocalLow"
    if local_low.is_dir():
        dirs.append(local_low)
    return dirs


def _parse_iso_utc(val: Any) -> dt.datetime | None:
    if not isinstance(val, str) or not val.strip():
        return None
    try:
        parsed = dt.datetime.fromisoformat(val.strip().replace("Z", "+00:00"))
        if parsed.tzinfo is None:
            parsed = parsed.replace(tzinfo=dt.timezone.utc)
        return parsed.astimezone(dt.timezone.utc)
    except Exception:
        return None


def _find_matching_f9_log(link: BackendLink, report: dict[str, Any]) -> dict[str, Any] | None:
    """Locate the local Unity F9 session JSON log closest to this session (when present on disk)."""
    candidates: list[Path] = []
    for base in _f9_search_dirs():
        if not base.exists():
            continue
        for pat in ("surgitwin_m4_session_*.json", "*session*.json"):
            try:
                candidates.extend(base.rglob(pat))
            except Exception:
                pass
    if not candidates:
        return None

    # Deduplicate preserving order
    unique: dict[Path, Path] = {}
    for c in candidates:
        if c.is_file() and "surgitwin_m4_session" in c.name.lower():
            unique[c.resolve()] = c.resolve()
    files = sorted(unique.values(), key=lambda p: p.stat().st_mtime, reverse=True)
    if not files:
        return None

    sid = str(report.get("session_id") or "")
    target_dt: dt.datetime | None = None
    if sid:
        sr = link._request("GET", f"/api/sessions/{sid}")
        if sr.ok and isinstance(sr.data, dict):
            target_dt = _parse_iso_utc(sr.data.get("ended_utc")) or _parse_iso_utc(sr.data.get("started_utc"))
    if target_dt is None:
        target_dt = _parse_iso_utc(report.get("created_utc"))

    best_path: Path | None = None
    best_data: dict[str, Any] | None = None
    best_diff = float("inf")

    for fp in files[:25]:
        try:
            raw = json.loads(fp.read_text(encoding="utf-8"))
            if not isinstance(raw, dict) or ("events" not in raw and "trajectory" not in raw):
                continue
        except Exception:
            continue
        f_dt = _parse_iso_utc(raw.get("created_utc")) or dt.datetime.fromtimestamp(fp.stat().st_mtime, tz=dt.timezone.utc)
        if target_dt is not None:
            diff = abs((f_dt - target_dt).total_seconds())
            if diff < best_diff:
                best_diff = diff
                best_path = fp
                best_data = raw
        else:
            best_path = fp
            best_data = raw
            best_diff = 0.0
            break

    # Accept exact/recent match within 12 hours
    if best_path is None or best_data is None:
        return None
    if target_dt is not None and best_diff > 43200.0:
        return None
    return {"file_path": str(best_path), "file_name": best_path.name, "data": best_data}


def _cleanup_local_patient_artifacts(patient_id: str, study_ids: list[str]) -> list[str]:
    """Remove all local PC files/cache entries referencing this patient or its studies."""
    removed: list[str] = []
    tokens = [t.lower() for t in [patient_id, *study_ids] if t]

    def _matches_name(name: str) -> bool:
        low = name.lower()
        return any(tok in low for tok in tokens)

    # 1. Clean outputs and temp exports in kits_pipeline/data/outputs
    if OUTPUTS_DIR.is_dir():
        for item in list(OUTPUTS_DIR.iterdir()):
            if _matches_name(item.name):
                try:
                    if item.is_dir():
                        shutil.rmtree(item, ignore_errors=True)
                    else:
                        item.unlink(missing_ok=True)
                    removed.append(str(item))
                except Exception:
                    pass

    # 2. Clean Unity StreamingAssets / Build StreamingAssets cached models (never delete built sample ST-TEST-SYN)
    streaming_roots = [
        REPO_ROOT / "unity" / "integrated" / "Assets" / "StreamingAssets" / "PatientModels",
        REPO_ROOT / "Build" / "SurgiTwin" / "SurgiTwin_Data" / "StreamingAssets" / "PatientModels",
    ]
    for sroot in streaming_roots:
        if not sroot.is_dir():
            continue
        for item in list(sroot.iterdir()):
            if _matches_name(item.name):
                try:
                    if item.is_dir():
                        shutil.rmtree(item, ignore_errors=True)
                    else:
                        item.unlink(missing_ok=True)
                    removed.append(str(item))
                except Exception:
                    pass

    # 3. Clean offline Unity AppData\LocalLow session logs / offline jsonl files referencing this patient/study
    for base in _f9_search_dirs():
        if not base.is_dir():
            continue
        for ext in ("*.json", "*.jsonl"):
            for fp in base.rglob(ext):
                if not fp.is_file():
                    continue
                if _matches_name(fp.name):
                    try:
                        fp.unlink(missing_ok=True)
                        removed.append(str(fp))
                        continue
                    except Exception:
                        pass
                try:
                    if fp.stat().st_size < 10 * 1024 * 1024:
                        head = fp.read_text(encoding="utf-8", errors="ignore")[:8192].lower()
                        if any(tok in head for tok in tokens):
                            fp.unlink(missing_ok=True)
                            removed.append(str(fp))
                except Exception:
                    pass

    return removed


app = FastAPI(
    title="SurgiTwin Web Console",
    version="1.0.0",
    description="Unified HTML Console for SurgiTwin CT reconstruction, Unity publishing, and simulation reports.",
)


@app.get("/", response_class=HTMLResponse)
def serve_index():
    if not INDEX_HTML_PATH.is_file():
        raise HTTPException(500, f"Missing UI template at {INDEX_HTML_PATH}")
    return HTMLResponse(
        content=INDEX_HTML_PATH.read_text(encoding="utf-8"),
        headers={"Cache-Control": "no-store, max-age=0"},
    )


@app.get("/api/ui/health")
def ui_health():
    link = _link()
    h = link.health()
    return {
        "console": "ok",
        "backend_online": bool(h.ok),
        "backend_url": link.base_url,
        "backend_error": "" if h.ok else h.error,
        "totalseg_available": is_totalsegmentator_available(),
        "sample_available": SAMPLE_CT_PATH.is_file(),
        "unity_exe_available": UNITY_EXE_PATH.is_file(),
        "unity_exe_path": str(UNITY_EXE_PATH),
    }


@app.get("/api/ui/state")
def ui_state():
    link = _link()
    h = link.health()
    patients: list[dict[str, Any]] = []
    patient_err = ""
    if h.ok:
        pr = link.list_patients()
        if pr.ok and isinstance(pr.data, list):
            for pt in pr.data:
                studies = pt.get("studies") or []
                for st in studies:
                    sid = st.get("study_id")
                    if st.get("model_status") == "ready" and sid:
                        mr = link.get_model(sid)
                        if mr.ok and isinstance(mr.data, dict):
                            st["model_id"] = mr.data.get("model_id")
                            st["is_synthetic"] = mr.data.get("is_synthetic")
                            st["model_files"] = mr.data.get("files") or []
                patients.append(pt)
        else:
            patient_err = pr.error

    with _LOCK:
        recon = _active_recon_summary()
        last_pub = STATE.last_published
        activity = list(STATE.activity)
        settings = dict(STATE.settings)

    return {
        "health": {
            "backend_online": bool(h.ok),
            "backend_url": link.base_url,
            "backend_error": "" if h.ok else h.error,
            "patient_error": patient_err,
            "totalseg_available": is_totalsegmentator_available(),
            "sample_available": SAMPLE_CT_PATH.is_file(),
            "unity_exe_available": UNITY_EXE_PATH.is_file(),
            "unity_exe_path": str(UNITY_EXE_PATH),
        },
        "settings": {k: v for k, v in settings.items() if k != "backend_api_key"} | {"has_api_key": bool(settings.get("backend_api_key"))},
        "patients": patients,
        "reconstruction": recon,
        "last_published": last_pub,
        "activity": activity,
    }


@app.post("/api/ui/settings")
def update_settings(payload: dict[str, Any] = Body(...)):
    with _LOCK:
        for key in ("name", "role", "org", "mail", "backend_url", "theme"):
            if key in payload and payload[key] is not None:
                STATE.settings[key] = str(payload[key]).strip()
        if payload.get("backend_api_key"):
            STATE.settings["backend_api_key"] = str(payload["backend_api_key"]).strip()
        if "J" in payload:
            STATE.settings["J"] = min(2.0, max(0.2, float(payload["J"])))
        if "Hz" in payload:
            STATE.settings["Hz"] = min(20, max(5, int(payload["Hz"])))
        if "hints" in payload:
            STATE.settings["hints"] = bool(payload["hints"])
        if "q" in payload:
            STATE.settings["q"] = 1 if int(payload["q"]) == 1 else 2
        if "to" in payload:
            STATE.settings["to"] = min(120, max(5, int(payload["to"])))
        _save_settings(STATE.settings)
        STATE.push_activity("Settings updated")
        return {"ok": True, "settings": {k: v for k, v in STATE.settings.items() if k != "backend_api_key"}}


@app.post("/api/ui/patients")
def register_patient(payload: dict[str, Any] = Body(...)):
    link = _link()
    pid = (payload.get("patient_id") or "").strip() or None
    if pid is not None:
        ok, err = validate_patient_id(pid)
        if not ok:
            raise HTTPException(422, err)

    sex_raw = (payload.get("sex") or "").strip().lower() or None
    if sex_raw not in ("male", "female", "other", "unknown"):
        sex_raw = None

    p_body: dict[str, Any] = {}
    if pid:
        p_body["patient_id"] = pid
    if payload.get("age_years") not in (None, ""):
        p_body["age_years"] = int(payload["age_years"])
    if sex_raw:
        p_body["sex"] = sex_raw

    # Accept display name ('name' or 'display_name') and disease safely
    dname = (payload.get("display_name") or payload.get("name") or "").strip()
    if dname:
        p_body["display_name"] = dname[:128]
    disease_val = (payload.get("disease") or "").strip()
    if disease_val:
        p_body["disease"] = disease_val[:128]

    for key in (
        "affected_side",
        "stone_location",
        "hydronephrosis",
        "symptoms",
        "referring_physician",
        "allergies",
        "clinical_notes",
        "study_description",
    ):
        val = (payload.get(key) or "").strip() if isinstance(payload.get(key), str) else payload.get(key)
        if val not in (None, ""):
            p_body[key] = val
    if payload.get("stone_size_mm") not in (None, ""):
        p_body["stone_size_mm"] = float(payload["stone_size_mm"])
    if payload.get("density_hu") not in (None, ""):
        p_body["density_hu"] = float(payload["density_hu"])

    res = link.create_patient(p_body)
    if not res.ok or not isinstance(res.data, dict):
        raise HTTPException(res.status_code or 400, res.error or "Failed to register patient.")

    created_pid = res.data["patient_id"]
    study_id = (payload.get("study_id") or "").strip() or ("STUDY-" + created_pid.replace("ST-", ""))
    ok_s, err_s = validate_study_id(study_id)
    if not ok_s:
        study_id = "STUDY-" + hashlib.md5(created_pid.encode()).hexdigest()[:6].upper()
    scan_date = (payload.get("scan_date") or "").strip() or dt.date.today().isoformat()
    s_res = link._request(
        "POST",
        "/api/studies",
        json={"patient_id": created_pid, "study_id": study_id, "scan_date": scan_date},
    )
    study_data = s_res.data if (s_res.ok and isinstance(s_res.data, dict)) else None
    label = dname or created_pid
    with _LOCK:
        STATE.push_activity(f"Patient registered – {label} ({created_pid})")
    return {"patient": res.data, "study": study_data}


@app.delete("/api/ui/patients/{patient_id}")
def delete_patient_completely(patient_id: str):
    clean_pid = (patient_id or "").strip()
    ok, err = validate_patient_id(clean_pid)
    if not ok:
        raise HTTPException(422, err)

    link = _link()
    # Fetch associated studies before deletion so disk cleanup covers all of them
    study_ids: list[str] = []
    det = link._request("GET", f"/api/patients/{clean_pid}")
    if det.ok and isinstance(det.data, dict):
        study_ids = [s.get("study_id") for s in (det.data.get("studies") or []) if s.get("study_id")]

    d_res = link.delete_patient(clean_pid)
    if not d_res.ok:
        raise HTTPException(d_res.status_code or 400, d_res.error or "Failed to delete patient.")

    data = d_res.data if isinstance(d_res.data, dict) else {}
    all_studies = list({*study_ids, *(data.get("studies_removed") or [])})
    local_removed = _cleanup_local_patient_artifacts(clean_pid, all_studies)

    with _LOCK:
        if STATE.last_published and STATE.last_published.get("patient_id") == clean_pid:
            STATE.last_published = None
        STATE.push_activity(f"Deleted patient {clean_pid} & all files")

    return {
        "ok": True,
        **data,
        "local_files_removed": local_removed,
    }


@app.post("/api/ui/load-sample")
def load_sample_and_reconstruct():
    if not SAMPLE_CT_PATH.is_file():
        raise HTTPException(404, f"Sample CT not found at {SAMPLE_CT_PATH}")

    ct_bytes = SAMPLE_CT_PATH.read_bytes()
    vol = load_nifti(SAMPLE_CT_PATH)
    mask_bytes = SAMPLE_MASK_PATH.read_bytes() if SAMPLE_MASK_PATH.is_file() else None
    mask_name = SAMPLE_MASK_PATH.name if SAMPLE_MASK_PATH.is_file() else None

    with _LOCK:
        _clear_recon()
        STATE.volume = vol
        STATE.mask_bytes = mask_bytes
        STATE.mask_filename = mask_name
        STATE.source_name = f"sample/{SAMPLE_CT_PATH.parent.name}/{SAMPLE_CT_PATH.name}"
        STATE.source_sha256 = hashlib.sha256(ct_bytes).hexdigest()
        recon = _run_reconstruction({"seg_mode": "auto_mask" if mask_bytes else "threshold", "label_preset": "kits23"})
        STATE.push_activity("Loaded KiTS23 sample case + generated 3D model")
        return recon


@app.post("/api/ui/upload-ct")
async def upload_ct_and_process(
    files: list[UploadFile] = File(...),
    patient_id: str = Form(""),
    study_id: str = Form(""),
    seg_mode: str = Form("auto_mask"),
    label_preset: str = Form("auto"),
    smoothing_iters: int = Form(10),
    decimate_ratio: float = Form(0.5),
    iso_threshold_hu: float = Form(300.0),
    iso_step: int = Form(2),
    insert_synthetic_stone: bool = Form(False),
    include_tumor: bool = Form(True),
    include_cyst: bool = Form(True),
):
    if not files:
        raise HTTPException(400, "No files selected.")

    nifti_files: list[tuple[str, bytes]] = []
    dicom_files: list[tuple[str, bytes]] = []
    doc_files: list[tuple[str, bytes]] = []

    for f in files:
        fname = Path(f.filename or "upload.bin").name
        data = await f.read()
        low = fname.lower()
        if low.endswith(".nii") or low.endswith(".nii.gz"):
            nifti_files.append((fname, data))
        elif low.endswith(".dcm") or low.endswith(".zip"):
            dicom_files.append((fname, data))
        else:
            doc_files.append((fname, data))

    link = _link()
    pid = patient_id.strip()
    sid = study_id.strip()
    attached_names = [fn for fn, _ in nifti_files + dicom_files + doc_files]

    if pid and sid:
        link.ensure_patient_and_study(pid, sid)
    if pid and attached_names:
        link.update_patient_profile(pid, {"attached_files": attached_names})

    for dname, dbytes in doc_files:
        if sid and dname.lower().endswith(".pdf"):
            try:
                link._request(
                    "POST",
                    f"/api/studies/{sid}/radiology-report",
                    files={"file": (dname, dbytes, "application/pdf")},
                )
            except Exception:
                pass
        elif sid and dname.lower().endswith(".txt"):
            try:
                link._request(
                    "POST",
                    f"/api/studies/{sid}/radiology-report",
                    files={"file": (dname, dbytes, "text/plain")},
                )
            except Exception:
                pass

    new_vol: Volume | None = None
    new_source = ""
    new_sha = ""
    new_mask_bytes: bytes | None = None
    new_mask_name: str | None = None

    # Sort NIfTI uploads into CT volume vs segmentation/annotation mask cleanly
    if nifti_files:
        ct_cand = None
        mask_cand = None
        fallback_masks: list[tuple[str, bytes]] = []
        for fname, data in nifti_files:
            low = fname.lower()
            is_primary_seg = any(tok in low for tok in ("seg", "mask", "label"))
            is_instance_ann = ("annotation" in low or "instance" in low)
            if is_primary_seg:
                mask_cand = (fname, data)
            elif is_instance_ann:
                fallback_masks.append((fname, data))
            elif ct_cand is None:
                ct_cand = (fname, data)
            else:
                fallback_masks.append((fname, data))
        if mask_cand is None and fallback_masks:
            mask_cand = fallback_masks[0]
        if mask_cand is not None:
            new_mask_bytes, new_mask_name = mask_cand[1], mask_cand[0]
        if ct_cand is not None:
            try:
                with tempfile.TemporaryDirectory() as tmpdir:
                    p = Path(tmpdir) / ct_cand[0]
                    p.write_bytes(ct_cand[1])
                    new_vol = load_nifti(p)
            except Exception as exc:
                raise HTTPException(400, f"Could not load NIfTI CT volume '{ct_cand[0]}': {exc}")
            new_source = ct_cand[0]
            new_sha = hashlib.sha256(ct_cand[1]).hexdigest()
    elif dicom_files:
        try:
            with tempfile.TemporaryDirectory() as tmpdir:
                tmp_path = Path(tmpdir)
                if len(dicom_files) == 1 and dicom_files[0][0].lower().endswith(".zip"):
                    zpath = tmp_path / dicom_files[0][0]
                    zpath.write_bytes(dicom_files[0][1])
                    new_vol = load_dicom_series(zpath)
                    new_source = dicom_files[0][0]
                    new_sha = hashlib.sha256(dicom_files[0][1]).hexdigest()
                    if sid:
                        try:
                            link._request(
                                "POST",
                                f"/api/studies/{sid}/upload",
                                files={"file": (dicom_files[0][0], dicom_files[0][1], "application/zip")},
                            )
                        except Exception:
                            pass
                else:
                    h = hashlib.sha256()
                    for idx, (fname, fbytes) in enumerate(dicom_files):
                        h.update(fbytes)
                        (tmp_path / f"{idx:04d}_{fname}").write_bytes(fbytes)
                    new_vol = load_dicom_series(tmp_path)
                    new_source = f"{len(dicom_files)} DICOM files ({dicom_files[0][0]})"
                    new_sha = h.hexdigest()
        except Exception as exc:
            raise HTTPException(400, f"Could not load DICOM series: {exc}")

    with _LOCK:
        if new_vol is None and new_mask_bytes is not None and STATE.volume is None:
            raise HTTPException(
                400,
                f"Uploaded '{new_mask_name}' looks like a segmentation/annotation mask without a CT volume. "
                "Please upload imaging.nii.gz together with segmentation.nii.gz (or click Load sample case first).",
            )
        if new_vol is not None:
            _clear_recon()
            STATE.volume = new_vol
            STATE.source_name = new_source
            STATE.source_sha256 = new_sha
            STATE.mask_bytes = new_mask_bytes
            STATE.mask_filename = new_mask_name
        elif new_mask_bytes is not None:
            STATE.mask_bytes = new_mask_bytes
            STATE.mask_filename = new_mask_name

        recon: dict[str, Any] | None = None
        if STATE.volume is not None and (new_vol is not None or new_mask_bytes is not None or not STATE.meshes):
            try:
                recon = _run_reconstruction(
                    {
                        "seg_mode": seg_mode,
                        "label_preset": label_preset,
                        "smoothing_iters": smoothing_iters,
                        "decimate_ratio": decimate_ratio,
                        "iso_threshold_hu": iso_threshold_hu,
                        "iso_step": iso_step,
                        "insert_synthetic_stone": insert_synthetic_stone,
                        "include_tumor": include_tumor,
                        "include_cyst": include_cyst,
                    }
                )
            except Exception as exc:
                raise HTTPException(400, f"3D reconstruction failed: {exc}")
            STATE.push_activity(f"Processed {new_source or new_mask_name or 'documents'} ({len(STATE.meshes)} structures)")
        else:
            STATE.push_activity(f"Attached {len(doc_files)} document(s) to {pid or 'session'}")
            recon = _active_recon_summary()

    return {"ok": True, "attached": attached_names, "reconstruction": recon}


@app.post("/api/ui/reconstruct")
def rebuild_active_model(payload: dict[str, Any] = Body(...)):
    with _LOCK:
        if STATE.volume is None:
            raise HTTPException(400, "Load a CT scan or sample case first.")
        try:
            recon = _run_reconstruction(payload)
            STATE.push_activity(f"3D model rebuilt ({len(STATE.meshes)} structures)")
            return recon
        except Exception as exc:
            raise HTTPException(400, str(exc))


@app.get("/api/ui/model-meshes")
def get_model_meshes(model_id: str | None = None, source: str = "auto"):
    if model_id and source != "active":
        return _resolve_model_meshes_from_backend(model_id)

    with _LOCK:
        if STATE.meshes:
            meshes_out = []
            for idx, (name, mesh) in enumerate(STATE.meshes.items()):
                stype = (
                    "stone"
                    if "stone" in name.lower()
                    else ("kidney" if "kidney" in name.lower() else ("tumor" if "tum" in name.lower() else ("cyst" if "cyst" in name.lower() else "structure")))
                )
                rgba = get_structure_color("stone" if "synthetic" in name.lower() else name, idx)
                meshes_out.append(
                    _mesh_to_web_payload(name, mesh, rgba, stats=STATE.meshes_stats.get(name), stype=stype)
                )
            return {
                "source": "active",
                "model_id": None,
                "meshes": meshes_out,
                "stats": STATE.meshes_stats,
                "notices": STATE.notices,
            }

    if model_id:
        return _resolve_model_meshes_from_backend(model_id)
    return {"source": "none", "meshes": []}


@app.get("/api/ui/ct-slice")
def get_ct_slice_png(
    plane: str = Query("axial", pattern="^(axial|coronal|sagittal)$"),
    idx: int | None = None,
    wl: float = 40.0,
    ww: float = 400.0,
    overlay: int = 1,
):
    with _LOCK:
        if STATE.volume is None:
            raise HTTPException(404, "No CT volume loaded.")
        count = STATE.volume.get_slice_count(plane)
        s_idx = (count // 2) if idx is None else max(0, min(count - 1, idx))
        sv = STATE.volume.get_slice(plane, s_idx)
        mask_img = (
            STATE.aligned_mask.get_slice(plane, s_idx).image
            if (overlay and STATE.aligned_mask is not None)
            else None
        )
        label_map = dict(STATE.label_map)

    lo = wl - ww * 0.5
    hi = wl + ww * 0.5
    norm = np.clip((sv.image.astype(np.float32) - lo) / max(1e-3, hi - lo), 0.0, 1.0)
    gray = (norm * 255.0).astype(np.uint8)
    rgb = np.stack([gray, gray, gray], axis=-1)

    if mask_img is not None and mask_img.shape == sv.image.shape:
        int_m = np.rint(mask_img).astype(np.int32)
        for lbl_i, lbl in enumerate(sorted(int(v) for v in np.unique(int_m) if int(v) > 0)):
            name = label_map.get(lbl, f"label_{lbl}")
            r, g, b, _ = get_structure_color(name, lbl_i)
            hit = int_m == lbl
            rgb[hit, 0] = (rgb[hit, 0] * 0.6 + r * 0.4).astype(np.uint8)
            rgb[hit, 1] = (rgb[hit, 1] * 0.6 + g * 0.4).astype(np.uint8)
            rgb[hit, 2] = (rgb[hit, 2] * 0.6 + b * 0.4).astype(np.uint8)

    # Flip vertically for radiological display orientation
    rgb = np.flipud(rgb)
    pil_img = Image.fromarray(rgb, mode="RGB")

    # Resample by true physical pixel spacing (sv.aspect_ratio = row_spacing / col_spacing)
    # so Coronal & Sagittal slices show true anatomical proportions matching Axial.
    ratio = float(sv.aspect_ratio) if getattr(sv, "aspect_ratio", 0.0) > 0.0 else 1.0
    w_px, h_px = pil_img.size
    if abs(ratio - 1.0) > 0.02:
        if ratio >= 1.0:
            target_w = w_px
            target_h = max(1, int(round(h_px * ratio)))
        else:
            target_w = max(1, int(round(w_px / ratio)))
            target_h = h_px
        max_dim = max(target_w, target_h)
        if max_dim > 768:
            scale = 768.0 / max_dim
            target_w = max(1, int(round(target_w * scale)))
            target_h = max(1, int(round(target_h * scale)))
        pil_img = pil_img.resize((target_w, target_h), Image.Resampling.BILINEAR)

    buf = io.BytesIO()
    pil_img.save(buf, format="PNG")
    return Response(
        buf.getvalue(),
        media_type="image/png",
        headers={"X-Slice-Index": str(s_idx), "X-Slice-Count": str(count)},
    )


@app.get("/api/ui/export/{fmt}")
def download_active_export(fmt: str):
    with _LOCK:
        cache = STATE.export_cache
        if not cache:
            raise HTTPException(404, "No 3D reconstruction available to export yet.")
        if fmt == "zip_stl":
            return Response(cache["zip_stl"], media_type="application/zip", headers={"Content-Disposition": 'attachment; filename="surgitwin_structures_stl.zip"'})
        if fmt == "glb":
            return Response(cache["scene_glb"], media_type="model/gltf-binary", headers={"Content-Disposition": 'attachment; filename="surgitwin_scene.glb"'})
        if fmt == "obj":
            return Response(cache["scene_obj"], media_type="text/plain", headers={"Content-Disposition": 'attachment; filename="surgitwin_scene.obj"'})
        if fmt == "json":
            return Response(cache["metadata_json"], media_type="application/json", headers={"Content-Disposition": 'attachment; filename="surgitwin_metadata.json"'})
    raise HTTPException(400, f"Unknown export format: {fmt}")


@app.post("/api/ui/publish")
def publish_package_to_backend(payload: dict[str, Any] = Body(...)):
    patient_id = (payload.get("patient_id") or "").strip()
    study_id = (payload.get("study_id") or "").strip()
    provenance = (payload.get("provenance") or "expert_annotation").strip()
    source_desc = (payload.get("source_description") or "").strip() or "CT reconstruction via SurgiTwin Web Console"
    insert_stone = bool(payload.get("insert_synthetic_stone", True))
    add_centerlines = bool(payload.get("add_generic_centerlines", True))
    stone_calyx = str(payload.get("stone_calyx") or "auto").lower()
    seed_raw = str(payload.get("stone_seed") or "").strip()
    include_tumor = bool(payload.get("include_tumor", True))
    include_cyst = bool(payload.get("include_cyst", True))
    radiology_report = (payload.get("radiology_report") or "").strip() or None

    ok_p, err_p = validate_patient_id(patient_id)
    if not ok_p:
        raise HTTPException(422, err_p)
    ok_s, err_s = validate_study_id(study_id)
    if not ok_s:
        raise HTTPException(422, err_s)
    if provenance not in PROVENANCE_VALID:
        raise HTTPException(422, f"Invalid provenance '{provenance}'.")

    parsed_seed: int | None = None
    if seed_raw:
        try:
            parsed_seed = int(seed_raw)
        except ValueError:
            raise HTTPException(422, "Stone seed must be an integer or blank.")

    with _LOCK:
        volume = STATE.volume
        aligned_mask = STATE.aligned_mask
        mask_bytes = STATE.mask_bytes
        mask_name = STATE.mask_filename or "mask.nii.gz"
        label_map = dict(STATE.label_map)
        opts = dict(STATE.last_recon_opts)

    if volume is None:
        raise HTTPException(400, "Load a CT volume (or sample case) in CT Scans before publishing.")

    with tempfile.TemporaryDirectory() as tmp_dir:
        tmp_path = Path(tmp_dir)
        if aligned_mask is None:
            if mask_bytes is not None:
                mp = tmp_path / Path(mask_name).name
                mp.write_bytes(mask_bytes)
                aligned_mask, _, label_map = load_and_align_mask(
                    mp, volume, label_names=LABEL_PRESETS.get(opts.get("label_preset", "auto"))
                )
            else:
                raise HTTPException(400, "A segmentation mask or TotalSegmentator output is required to build a Unity patient_model package.")

        if not label_map:
            unique_ids = set(np.unique(aligned_mask.array.astype(np.int32)).tolist())
            unique_ids.discard(0)
            label_map = dict(KITS23_LABELS) if (unique_ids and unique_ids.issubset({1, 2, 3})) else dict(TOTALSEGMENTATOR_LABELS)

        pkg_out = tmp_path / "pkg"
        pkg = build_patient_model_package(
            volume=volume,
            labelmap_volume=aligned_mask,
            label_names=label_map,
            out_dir=pkg_out,
            patient_id=patient_id,
            study_id=study_id,
            source_description=source_desc,
            provenance_for_labels=provenance,
            insert_synthetic_stone=insert_stone,
            add_generic_centerlines=add_centerlines,
            smoothing_iters=int(opts.get("smoothing_iters", 10)),
            decimate_ratio=float(opts.get("decimate_ratio", 0.5)),
            stone_calyx=stone_calyx,
            stone_seed=parsed_seed,
            include_tumor=include_tumor,
            include_cyst=include_cyst,
        )

        schema_errs = validate_package_metadata(pkg["metadata"])
        if schema_errs:
            raise HTTPException(422, "Schema validation failed: " + "; ".join(schema_errs[:8]))

        zip_bytes = zip_package_directory(pkg["output_dir"])
        link = _link()
        ens = link.ensure_patient_and_study(patient_id, study_id, radiology_report=radiology_report)
        if not ens.ok:
            raise HTTPException(ens.status_code or 502, f"Patient/study registration failed: {ens.error}")

        up = link.upload_model_zip(study_id, zip_bytes)
        if not up.ok or not isinstance(up.data, dict):
            raise HTTPException(up.status_code or 502, f"Package upload failed: {up.error}")

    with _LOCK:
        STATE.last_published = up.data
        STATE.push_activity(f"Published Unity model {up.data.get('model_id')} for {patient_id}/{study_id}")
    return {"ok": True, "published": up.data, "notices": pkg["metadata"].get("alignment_notices", [])}


@app.get("/api/ui/reports")
def ui_list_reports_and_sessions():
    link = _link()
    s_res = link.list_sessions()
    r_res = link.list_reports()
    sessions = s_res.data if (s_res.ok and isinstance(s_res.data, list)) else []
    reports = r_res.data if (r_res.ok and isinstance(r_res.data, list)) else []
    rep_by_session = {r.get("session_id"): r for r in reports if isinstance(r, dict)}

    items: list[dict[str, Any]] = []
    for s in sessions:
        sid = s.get("session_id")
        rep = rep_by_session.get(sid)
        dur = None
        if rep and isinstance(rep.get("summary"), dict):
            dur = rep["summary"].get("total_duration_s")
        elif s.get("started_utc") and s.get("ended_utc"):
            try:
                t0 = dt.datetime.fromisoformat(s["started_utc"].replace("Z", "+00:00"))
                t1 = dt.datetime.fromisoformat(s["ended_utc"].replace("Z", "+00:00"))
                dur = max(0.0, (t1 - t0).total_seconds())
            except Exception:
                dur = None
        items.append(
            {
                "session_id": sid,
                "report_id": rep.get("report_id") if rep else None,
                "patient_id": s.get("patient_id") or (rep.get("patient_id") if rep else "—"),
                "study_id": s.get("study_id"),
                "procedure": s.get("procedure", "RIRS"),
                "status": s.get("status"),
                "started_utc": s.get("started_utc"),
                "ended_utc": s.get("ended_utc"),
                "event_count": s.get("event_count", 0),
                "duration_s": dur,
                "summary": rep.get("summary") if rep else None,
            }
        )
    return {"items": items, "reports": reports, "sessions": sessions}


@app.get("/api/ui/reports/{target_id}")
def ui_get_report_detail(target_id: str):
    link = _link()
    report, events = _resolve_report_and_events(link, target_id)
    f9_log = _find_matching_f9_log(link, report)
    return {
        "report": report,
        "events": events,
        "f9_log_file": f9_log.get("file_name") if f9_log else None,
        "has_f9_log": bool(f9_log),
    }


@app.get("/api/ui/reports/{target_id}/download")
def ui_download_report(target_id: str, fmt: str = Query("pdf", pattern="^(pdf|docx|xlsx)$")):
    link = _link()
    report, events = _resolve_report_and_events(link, target_id)
    rid = report.get("report_id") or target_id

    if fmt == "pdf":
        pdf_res = link.download_report_pdf(rid)
        if not pdf_res.ok or not isinstance(pdf_res.data, (bytes, bytearray)):
            raise HTTPException(pdf_res.status_code or 502, pdf_res.error or "Failed to generate PDF.")
        return Response(
            bytes(pdf_res.data),
            media_type="application/pdf",
            headers={"Content-Disposition": f'attachment; filename="{rid}.pdf"'},
        )
    f9_log = _find_matching_f9_log(link, report)
    if fmt == "docx":
        data = build_docx(report, events, f9_log=f9_log)
        return Response(
            data,
            media_type="application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            headers={"Content-Disposition": f'attachment; filename="{rid}.docx"'},
        )
    data = build_xlsx(report, events, f9_log=f9_log)
    return Response(
        data,
        media_type="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        headers={"Content-Disposition": f'attachment; filename="{rid}.xlsx"'},
    )


@app.post("/api/ui/extract-pdf-text")
async def ui_extract_pdf_text(file: UploadFile = File(...)):
    text, truncated = extract_pdf_text(await file.read(), max_chars=MAX_RADIOLOGY_REPORT_CHARS)
    return {"text": text, "truncated": truncated}


@app.post("/api/ui/launch-unity")
def launch_unity_player():
    if not UNITY_EXE_PATH.is_file():
        return JSONResponse(
            status_code=404,
            content={
                "ok": False,
                "message": f"Built Unity executable not found at {UNITY_EXE_PATH}. Open unity/integrated in Unity Editor instead.",
            },
        )
    subprocess.Popen([str(UNITY_EXE_PATH)], cwd=str(UNITY_EXE_PATH.parent))
    with _LOCK:
        STATE.push_activity("Launched Unity SurgiTwin simulator")
    return {"ok": True, "message": f"Launched {UNITY_EXE_PATH.name}. Press Refresh in Unity's patient list."}


if __name__ == "__main__":
    import uvicorn

    uvicorn.run("web_app:app", host="127.0.0.1", port=8501, reload=False)
