"""End-to-end and unit tests for SurgiTwin Console (package_builder + backend_link + Simulator Link tab)."""

from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time

import jsonschema
import numpy as np
import pytest
import requests
from streamlit.testing.v1 import AppTest
import trimesh

from core.backend_link import (
    BackendLink,
    extract_pdf_text,
    validate_patient_id,
    validate_study_id,
    zip_package_directory,
)
from core.io_loader import load_nifti
from core.m2_generic import centerline as m2_centerline
from core.meshing import KITS23_LABELS, TOTALSEGMENTATOR_LABELS
from core.package_builder import (
    GENERIC_CENTERLINES_LIMITATION,
    build_patient_model_package,
    validate_package_metadata,
)
from core.segmentation import load_and_align_mask
from core.stone_insertion import points_inside_mesh
from core.volume import Volume

KITS_DIR = Path(__file__).resolve().parents[1]
REPO_ROOT = KITS_DIR.parent
SAMPLE_DIR = KITS_DIR / "data" / "sample" / "kits23_case_00064"
SAMPLE_CT = SAMPLE_DIR / "imaging.nii.gz"
SAMPLE_MASK = SAMPLE_DIR / "segmentation.nii.gz"
MODEL_PKG_DIR = REPO_ROOT / "model_packages" / "kits23_real"
TEAM_M1_DIR = REPO_ROOT / "team_m1"
CENTERLINES_SCHEMA_PATH = REPO_ROOT / "team_m2" / "schemas" / "centerlines.schema.json"

EXPECTED_SAMPLE_GLB_SHA256 = {
    "cyst.glb": "61ef2da578de75b6405af3e47dc40dd34f9d0c2d7573f72380b1eb273cbfa336",
    "kidney_left.glb": "0b5e9a33ee1e57d2bf3b1be55eac6d5f9d1311fb44ccab8b93383d870d99edbf",
    "kidney_right.glb": "0206b39340838d5e032f6301d60ddb69fc7e16126016ced76cd188ac562c9bb1",
    "stone_001.glb": "5106d34c710ffd8ac9880a1633c2338bc76e613de2bc5992c5fd8562752abed8",
    "tumor.glb": "9ee32512e80bc7b41bfea362d1f245a11fd071d6e8ee1b7a328d00f80e5d8e6c",
}


def _sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _find_team_m1_python() -> Path:
    candidates = [
        Path(os.environ.get("TEMP", tempfile.gettempdir())) / "venv_m1" / "Scripts" / "python.exe",
        TEAM_M1_DIR / ".venv" / "Scripts" / "python.exe",
    ]
    for cand in candidates:
        if cand.is_file():
            return cand
    pytest.fail(f"No team_m1 Python venv found in {[str(c) for c in candidates]}")


def _free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


def _make_synthetic_totalseg_pair() -> tuple[Volume, Volume]:
    shape = (48, 48, 48)
    ct_data = np.full(shape, -100.0, dtype=np.float32)
    mask_data = np.zeros(shape, dtype=np.int32)
    zz, yy, xx = np.ogrid[:48, :48, :48]

    # Kidney right (x near 12 -> negative R in +spacing LPS/RAS depending on affine; two clear separate kidneys)
    kr = ((xx - 14) ** 2 + (yy - 24) ** 2 + (zz - 24) ** 2) <= 6**2
    kl = ((xx - 34) ** 2 + (yy - 24) ** 2 + (zz - 24) ** 2) <= 6**2
    cyst_l = ((xx - 34) ** 2 + (yy - 28) ** 2 + (zz - 24) ** 2) <= 2**2
    ct_data[kr | kl] = 45.0
    mask_data[kr] = 2  # TotalSegmentator: kidney_right
    mask_data[kl] = 3  # TotalSegmentator: kidney_left
    mask_data[cyst_l] = 23  # TotalSegmentator: kidney_cyst_left

    vol = Volume(
        array=ct_data,
        spacing=(1.0, 1.0, 1.0),
        origin=(0.0, 0.0, 0.0),
        direction=np.eye(3, dtype=np.float64),
        modality="CT",
    )
    mask = Volume(
        array=mask_data,
        spacing=(1.0, 1.0, 1.0),
        origin=(0.0, 0.0, 0.0),
        direction=np.eye(3, dtype=np.float64),
        modality="SEG",
    )
    return vol, mask


@pytest.fixture
def live_m1_backend(tmp_path: Path):
    py_exe = _find_team_m1_python()
    port = _free_port()
    db_path = tmp_path / "test_surgitwin.db"
    storage_dir = tmp_path / "studies"
    storage_dir.mkdir(parents=True, exist_ok=True)

    env = os.environ.copy()
    env["DATABASE_URL"] = f"sqlite:///{db_path.as_posix()}"
    env["STORAGE_ROOT"] = str(storage_dir)
    env["REQUIRE_AUTH"] = "1"
    env["API_KEYS"] = "svc-key:service,doc-key:doctor"
    env["JWT_SECRET"] = "test-secret-for-console-integration"

    proc = subprocess.Popen(
        [str(py_exe), "-m", "uvicorn", "backend.app.main:app", "--host", "127.0.0.1", "--port", str(port)],
        cwd=str(TEAM_M1_DIR),
        env=env,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
    )
    base_url = f"http://127.0.0.1:{port}"
    try:
        deadline = time.monotonic() + 20.0
        ready = False
        while time.monotonic() < deadline:
            if proc.poll() is not None:
                out = proc.stdout.read() if proc.stdout else ""
                pytest.fail(f"uvicorn exited prematurely ({proc.returncode}): {out}")
            try:
                r = requests.get(f"{base_url}/api/health", timeout=0.5)
                if r.status_code == 200:
                    ready = True
                    break
            except requests.RequestException:
                pass
            time.sleep(0.2)
        if not ready:
            pytest.fail("Timed out waiting for team_m1 backend to become healthy.")
        yield base_url
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait(timeout=5)


def test_build_patient_model_package_kits23_sample_hashes_and_schema(tmp_path: Path) -> None:
    if not SAMPLE_CT.is_file() or not SAMPLE_MASK.is_file():
        pytest.skip("KiTS23 sample not present under data/sample")

    vol = load_nifti(SAMPLE_CT)
    aligned_mask, _, _ = load_and_align_mask(SAMPLE_MASK, vol, label_names=KITS23_LABELS)

    out_dir = tmp_path / "kits23_pkg"
    res = build_patient_model_package(
        volume=vol,
        labelmap_volume=aligned_mask,
        label_names=KITS23_LABELS,
        out_dir=out_dir,
        patient_id="ST-K064",
        study_id="STUDY-K064",
        source_description="KiTS23 case_00064 (public, de-identified, demonstration only)",
        provenance_for_labels="expert_annotation",
        insert_synthetic_stone=True,
    )

    meta = res["metadata"]
    assert validate_package_metadata(meta) == []
    assert meta["patient_id"] == "ST-K064"
    assert meta["study_id"] == "STUDY-K064"
    assert meta["is_synthetic"] is True
    assert "data_warning" in meta and meta["data_warning"]

    for name, expected_hash in EXPECTED_SAMPLE_GLB_SHA256.items():
        built_file = out_dir / name
        assert built_file.is_file(), f"Missing {name}"
        actual_hash = _sha256_bytes(built_file.read_bytes())
        assert actual_hash == expected_hash, f"GLB hash changed for {name}"
        if (MODEL_PKG_DIR / name).is_file():
            assert actual_hash == _sha256_bytes((MODEL_PKG_DIR / name).read_bytes())


def test_build_patient_model_package_totalseg_and_explicit_provenance(tmp_path: Path) -> None:
    vol, mask = _make_synthetic_totalseg_pair()

    # Must refuse to guess provenance when caller omits provenance_for_labels
    with pytest.raises(ValueError, match="provenance_for_labels"):
        build_patient_model_package(
            volume=vol,
            labelmap_volume=mask,
            label_names=TOTALSEGMENTATOR_LABELS,
            out_dir=tmp_path / "missing_prov",
            patient_id="ST-T001",
            study_id="STUDY-T001",
            source_description="Test volume",
            provenance_for_labels=None,
            insert_synthetic_stone=False,
        )

    out_dir = tmp_path / "totalseg_pkg"
    res = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=TOTALSEGMENTATOR_LABELS,
        out_dir=out_dir,
        patient_id="ST-T001",
        study_id="STUDY-T001",
        source_description="TotalSegmentator synthetic test volume",
        provenance_for_labels="ai_generated",
        insert_synthetic_stone=False,
    )
    meta = res["metadata"]
    assert validate_package_metadata(meta) == []
    assert meta["is_synthetic"] is False
    assert all(s["provenance"] == "ai_generated" for s in meta["structures"])
    assert any(s["type"] == "cyst" for s in meta["structures"])
    assert not any(s["type"] == "stone" for s in meta["structures"])


def test_backend_link_validation_offline_and_schema_guard(tmp_path: Path) -> None:
    # Bad patient_id & study_id validation
    ok_p, msg_p = validate_patient_id("KITS-00064")
    assert ok_p is False and "ST-" in msg_p
    ok_s, _ = validate_study_id("bad study!")
    assert ok_s is False

    # Offline friendly error
    unused_port = _free_port()
    offline_link = BackendLink(base_url=f"http://127.0.0.1:{unused_port}", api_key="svc-key", timeout_s=0.5)
    h = offline_link.health()
    assert h.ok is False
    assert "unreachable" in h.error.lower() or "timed out" in h.error.lower()

    # Refuses bad patient_id before making HTTP call
    bad = offline_link.ensure_patient_and_study("KITS-00064", "STUDY-K064")
    assert bad.ok is False
    assert bad.status_code == 422

    # Schema failure blocks bad provenance or non-compliant patient_id
    vol, mask = _make_synthetic_totalseg_pair()
    res = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=TOTALSEGMENTATOR_LABELS,
        out_dir=tmp_path / "schema_test",
        patient_id="ST-T002",
        study_id="STUDY-T002",
        source_description="Schema guard test",
        provenance_for_labels="ai_generated",
        insert_synthetic_stone=False,
    )
    bad_meta = dict(res["metadata"])
    bad_meta["structures"] = [dict(res["metadata"]["structures"][0], provenance="invented_bad_provenance")]
    errs = validate_package_metadata(bad_meta)
    assert errs, "Expected schema validation error for invalid provenance"


def test_live_backend_publish_and_download_sha256_match(live_m1_backend: str, tmp_path: Path) -> None:
    if not SAMPLE_CT.is_file() or not SAMPLE_MASK.is_file():
        pytest.skip("KiTS23 sample not present under data/sample")

    vol = load_nifti(SAMPLE_CT)
    aligned_mask, _, _ = load_and_align_mask(SAMPLE_MASK, vol, label_names=KITS23_LABELS)

    pkg_dir = tmp_path / "live_pkg"
    res = build_patient_model_package(
        volume=vol,
        labelmap_volume=aligned_mask,
        label_names=KITS23_LABELS,
        out_dir=pkg_dir,
        patient_id="ST-K064",
        study_id="STUDY-K064",
        source_description="KiTS23 case_00064 (public, de-identified, demonstration only)",
        provenance_for_labels="expert_annotation",
        insert_synthetic_stone=True,
        add_generic_centerlines=True,
    )
    assert validate_package_metadata(res["metadata"]) == []
    assert res["metadata"].get("centerlines_file") == "centerlines.json"
    zip_bytes = zip_package_directory(pkg_dir)

    # Wrong API key must fail under REQUIRE_AUTH=1
    bad_auth = BackendLink(base_url=live_m1_backend, api_key="wrong-key", timeout_s=5.0)
    assert bad_auth.list_patients().ok is False

    link = BackendLink(base_url=live_m1_backend, api_key="svc-key", timeout_s=10.0)
    assert link.health().ok is True

    rad_text = "Left lower-pole 8 mm test finding; no hydronephrosis (synthetic demo)."
    ens = link.ensure_patient_and_study("ST-K064", "STUDY-K064", radiology_report=rad_text)
    assert ens.ok is True, ens.error
    assert ens.data["radiology_report"] == rad_text
    assert ens.data["radiology_report_file"] is None

    up = link.upload_model_zip("STUDY-K064", zip_bytes)
    assert up.ok is True, up.error
    model_id = up.data["model_id"]
    assert model_id.startswith("MODEL-")

    got = link.get_model("STUDY-K064")
    assert got.ok is True, got.error
    assert got.data["model_id"] == model_id
    assert got.data["is_synthetic"] is True

    for fname in ("kidney_left.glb", "metadata.json", "centerlines.json"):
        dl = link.download_model_file(model_id, fname)
        assert dl.ok is True, dl.error
        assert _sha256_bytes(dl.data) == _sha256_bytes((pkg_dir / fname).read_bytes())


def test_app_simulator_link_offline_and_online(
    live_m1_backend: str, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    if not SAMPLE_CT.is_file() or not SAMPLE_MASK.is_file():
        pytest.skip("KiTS23 sample not present under data/sample")

    monkeypatch.delenv("SURGITWIN_SHOW_RADIOLOGY", raising=False)

    # 1. Offline mode: status strip + exact SETUP.md start command + existing app works
    unused_port = _free_port()
    at_off = AppTest.from_file(str(KITS_DIR / "app.py"), default_timeout=60)
    at_off.run()
    url_widget = [w for w in at_off.text_input if w.label == "Backend Base URL"][0]
    url_widget.set_value(f"http://127.0.0.1:{unused_port}").run()

    all_off_text = " ".join(
        [w.value for w in at_off.warning] + [w.value for w in at_off.error] + [c.value for c in at_off.code]
    )
    assert "Backend: OFFLINE" in all_off_text
    assert "uvicorn backend.app.main:app --reload" in all_off_text

    # Existing "Load sample case (KiTS23)" still works while offline
    load_btn = [b for b in at_off.button if "Load sample case" in b.label][0]
    load_btn.click().run()
    assert at_off.session_state["volume"] is not None

    # 2. Online mode with flag OFF: radiology UI absent, publish & centerlines & report still work
    at_on = AppTest.from_file(str(KITS_DIR / "app.py"), default_timeout=90)
    at_on.run()
    [w for w in at_on.text_input if w.label == "Backend Base URL"][0].set_value(live_m1_backend).run()
    [b for b in at_on.button if "Load sample case" in b.label][0].click().run()

    success_text = " ".join(s.value for s in at_on.success)
    assert "Backend: ONLINE" in success_text

    assert [t for t in at_on.text_area if t.label == "Radiology report"] == []
    assert not any("Do NOT include real patient names" in w.value for w in at_on.warning)

    nav_cb = [c for c in at_on.checkbox if "GENERIC placeholder collecting system" in c.label][0]
    assert nav_cb.value is True

    prov_sb = [s for s in at_on.selectbox if s.label == "Mask provenance (required)"][0]
    prov_sb.select("Reference annotation (e.g. KiTS23)").run()

    pub_btn = [b for b in at_on.button if b.label == "Build package and publish"][0]
    pub_btn.click().run()

    pub_info = at_on.session_state["sim_last_published"]
    assert isinstance(pub_info, dict)
    model_id = pub_info["model_id"]
    assert model_id.startswith("MODEL-")
    published_names = {f["name"] for f in pub_info["files"]}
    assert "centerlines.json" in published_names
    msg_blob = " ".join([s.value for s in at_on.success] + [i.value for i in at_on.info])
    assert "Open the Unity simulator, go to the patient list and press Refresh." in msg_blob

    study_resp = requests.get(
        f"{live_m1_backend}/api/studies/STUDY-K064",
        headers={"X-API-Key": "svc-key"},
        timeout=5.0,
    )
    assert study_resp.status_code == 200
    assert study_resp.json()["radiology_report"] is None
    assert study_resp.json()["radiology_report_file"] is None

    # Create a real closed simulation session on the live backend and fetch report via Console
    headers = {"X-API-Key": "svc-key"}
    s_resp = requests.post(
        f"{live_m1_backend}/api/sessions",
        json={"study_id": "STUDY-K064", "procedure": "RIRS", "model_id": model_id},
        headers=headers,
        timeout=5.0,
    )
    assert s_resp.status_code == 201, s_resp.text
    session_id = s_resp.json()["session_id"]
    end_resp = requests.post(f"{live_m1_backend}/api/sessions/{session_id}/end", headers=headers, timeout=5.0)
    assert end_resp.status_code == 200, end_resp.text

    [w for w in at_on.text_input if w.label == "Session ID"][0].set_value(session_id).run()
    [b for b in at_on.button if b.label == "Fetch session report"][0].click().run()

    last_rep = at_on.session_state["sim_last_report"]
    assert last_rep["report"]["session_id"] == session_id
    assert last_rep["pdf_bytes"].startswith(b"%PDF")


def test_app_radiology_report_ui_when_enabled(live_m1_backend: str, monkeypatch: pytest.MonkeyPatch) -> None:
    if not SAMPLE_CT.is_file() or not SAMPLE_MASK.is_file():
        pytest.skip("KiTS23 sample not present under data/sample")

    monkeypatch.setenv("SURGITWIN_SHOW_RADIOLOGY", "1")
    at = AppTest.from_file(str(KITS_DIR / "app.py"), default_timeout=90)
    at.run()
    [w for w in at.text_input if w.label == "Backend Base URL"][0].set_value(live_m1_backend).run()
    [b for b in at.button if "Load sample case" in b.label][0].click().run()

    rad_areas = [t for t in at.text_area if t.label == "Radiology report"]
    assert len(rad_areas) == 1
    assert any("Do NOT include real patient names" in w.value for w in at.warning)

    rad_areas[0].set_value("Anonymized CT: bilateral kidneys; synthetic test note.").run()
    [s for s in at.selectbox if s.label == "Mask provenance (required)"][0].select(
        "Reference annotation (e.g. KiTS23)"
    ).run()
    [b for b in at.button if b.label == "Build package and publish"][0].click().run()

    pub_info = at.session_state["sim_last_published"]
    assert isinstance(pub_info, dict) and pub_info["model_id"].startswith("MODEL-")

    study_resp = requests.get(
        f"{live_m1_backend}/api/studies/STUDY-K064",
        headers={"X-API-Key": "svc-key"},
        timeout=5.0,
    )
    assert study_resp.status_code == 200
    assert study_resp.json()["radiology_report"] == "Anonymized CT: bilateral kidneys; synthetic test note."
    assert study_resp.json()["radiology_report_file"] is None


def _build_minimal_pdf(text: str) -> bytes:
    """Create a valid minimal 1-page uncompressed PDF containing ``text`` for pypdf tests."""
    safe = text.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)")
    stream = f"BT /F1 12 Tf 72 720 Td ({safe}) Tj ET".encode("latin-1")
    objs = [
        b"1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
        b"2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
        b"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n",
        f"4 0 obj\n<< /Length {len(stream)} >>\nstream\n".encode("ascii") + stream + b"\nendstream\nendobj\n",
        b"5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
    ]
    out = bytearray(b"%PDF-1.4\n")
    offsets = []
    for obj in objs:
        offsets.append(len(out))
        out.extend(obj)
    xref_pos = len(out)
    out.extend(f"xref\n0 {len(objs) + 1}\n0000000000 65535 f \n".encode("ascii"))
    for off in offsets:
        out.extend(f"{off:010d} 00000 n \n".encode("ascii"))
    out.extend(
        f"trailer\n<< /Size {len(objs) + 1} /Root 1 0 R >>\nstartxref\n{xref_pos}\n%%EOF\n".encode("ascii")
    )
    return bytes(out)


def test_extract_pdf_text_local_only() -> None:
    pdf_bytes = _build_minimal_pdf("Left lower-pole calculus 8 mm; no hydronephrosis.")
    extracted, truncated = extract_pdf_text(pdf_bytes)
    assert truncated is False
    assert "Left lower-pole calculus 8 mm" in extracted


def test_kits23_generic_centerlines_geometry_and_schema(tmp_path: Path) -> None:
    if not SAMPLE_CT.is_file() or not SAMPLE_MASK.is_file():
        pytest.skip("KiTS23 sample not present under data/sample")

    vol = load_nifti(SAMPLE_CT)
    aligned_mask, _, _ = load_and_align_mask(SAMPLE_MASK, vol, label_names=KITS23_LABELS)
    out_dir = tmp_path / "kits23_nav_test"

    res = build_patient_model_package(
        volume=vol,
        labelmap_volume=aligned_mask,
        label_names=KITS23_LABELS,
        out_dir=out_dir,
        patient_id="ST-K064",
        study_id="STUDY-K064",
        source_description="KiTS23 case_00064 (public, de-identified, demonstration only)",
        provenance_for_labels="expert_annotation",
        insert_synthetic_stone=True,
        add_generic_centerlines=True,
    )
    meta = res["metadata"]
    assert validate_package_metadata(meta) == []
    assert meta["centerlines_file"] == "centerlines.json"
    assert meta["centerlines_source"] == "generic"
    assert GENERIC_CENTERLINES_LIMITATION in meta["limitations"]

    # 3(a) schema + structural validation
    cl_doc = json.loads((out_dir / "centerlines.json").read_text(encoding="utf-8"))
    cl_schema = json.loads(CENTERLINES_SCHEMA_PATH.read_text(encoding="utf-8"))
    jsonschema.validate(cl_doc, cl_schema)
    probs, warns = m2_centerline.validate_document(cl_doc)
    assert probs == [], probs

    # 3(b) & 3(c) hub checks & Unity transform (-x, y, z)
    hub_info: dict[str, dict[str, object]] = {}
    for side, kname in (("right", "kidney_right"), ("left", "kidney_left")):
        kmesh = trimesh.load(out_dir / f"{kname}.glb", force="mesh")
        hub_glb = [l for l in cl_doc["sides"][side]["landmarks"] if l["name"] == "pelvis_hub"][0]["point_m"]
        hub_unity = (-hub_glb[0], hub_glb[1], hub_glb[2])
        inside = bool(points_inside_mesh(kmesh, np.array(hub_glb, dtype=np.float64))[0])
        hub_info[side] = {"glb": hub_glb, "unity": hub_unity, "inside": inside}

    centroid_m = meta["coordinate_system"]["model_centroid_m"]
    assert hub_info["right"]["unity"][0] > hub_info["left"]["unity"][0]
    assert hub_info["right"]["unity"][0] - centroid_m[0] > 0

    # 3(d) minimum radius over all paths >= 1.4 mm
    radii_mm = [
        r * 1000.0
        for side_data in cl_doc["sides"].values()
        for path in [side_data["ureter"], *side_data["calyces"]]
        for r in path["radii_m"]
    ]
    min_r_mm = min(radii_mm)
    max_r_mm = max(radii_mm)
    assert min_r_mm >= 1.4, f"Minimum placeholder radius {min_r_mm:.3f} mm < 1.4 mm"

    # 3(e) path to synthetic stone's calyx
    targets = [
        (side, c["id"], c["target_stone"], c["points_m"][-1])
        for side, sdata in cl_doc["sides"].items()
        for c in sdata["calyces"]
        if c.get("target_stone")
    ]
    assert ("left", "calyx_middle_left", "stone_001") in [(t[0], t[1], t[2]) for t in targets]

    print(
        f"\n[KiTS23 Geometry] hub_right_glb={hub_info['right']['glb']} "
        f"hub_right_unity={hub_info['right']['unity']} inside_right={hub_info['right']['inside']} | "
        f"hub_left_glb={hub_info['left']['glb']} hub_left_unity={hub_info['left']['unity']} "
        f"inside_left={hub_info['left']['inside']} | min_radius_mm={min_r_mm:.3f} max_radius_mm={max_r_mm:.3f} | "
        f"target_stones={[(t[0], t[1], t[2]) for t in targets]} | doc_warnings={warns}"
    )


@pytest.mark.xfail(
    strict=True,
    reason=(
        "Unmodified Member 2 generic_collecting_system.nudge() falls back to kidney mask CoM c, which lies "
        "in the hollow concave renal hilum of KiTS23 kidney parenchyma (EDT=0), so points_inside_mesh is False."
    ),
)
def test_kits23_hubs_inside_kidney_meshes_strict(tmp_path: Path) -> None:
    if not SAMPLE_CT.is_file() or not SAMPLE_MASK.is_file():
        pytest.skip("KiTS23 sample not present under data/sample")

    vol = load_nifti(SAMPLE_CT)
    aligned_mask, _, _ = load_and_align_mask(SAMPLE_MASK, vol, label_names=KITS23_LABELS)
    out_dir = tmp_path / "kits23_hub_check"
    build_patient_model_package(
        volume=vol,
        labelmap_volume=aligned_mask,
        label_names=KITS23_LABELS,
        out_dir=out_dir,
        patient_id="ST-K064",
        study_id="STUDY-K064",
        source_description="KiTS23 hub containment check",
        provenance_for_labels="expert_annotation",
        insert_synthetic_stone=True,
        add_generic_centerlines=True,
    )
    cl_doc = json.loads((out_dir / "centerlines.json").read_text(encoding="utf-8"))
    for side, kname in (("right", "kidney_right"), ("left", "kidney_left")):
        kmesh = trimesh.load(out_dir / f"{kname}.glb", force="mesh")
        hub_glb = [l for l in cl_doc["sides"][side]["landmarks"] if l["name"] == "pelvis_hub"][0]["point_m"]
        assert bool(points_inside_mesh(kmesh, np.array(hub_glb, dtype=np.float64))[0]) is True


def test_solid_kidneys_hubs_inside_mesh_and_single_kidney_skip(tmp_path: Path) -> None:
    # 1. Centered solid bilateral kidneys in LPS mm (patient centered around origin -> Unity +X right)
    shape = (80, 64, 96)  # (z, y, x)
    ct_data = np.full(shape, -100.0, dtype=np.float32)
    mask_data = np.zeros(shape, dtype=np.int32)
    zz, yy, xx = np.ogrid[:80, :64, :96]
    # LPS origin=(-96, -64, -80), spacing=(2, 2, 2): ix<48 has Lx < 0 (patient right, +x_R); ix>48 has Lx > 0 (left)
    kr = ((xx - 26) ** 2 + (yy - 32) ** 2 + (zz - 40) ** 2) <= 10**2
    kl = ((xx - 70) ** 2 + (yy - 32) ** 2 + (zz - 40) ** 2) <= 10**2
    mask_data[kr] = 2  # kidney_right
    mask_data[kl] = 3  # kidney_left
    vol = Volume(ct_data, spacing=(2.0, 2.0, 2.0), origin=(-96.0, -64.0, -80.0), direction=np.eye(3), modality="CT")
    mask = Volume(mask_data, spacing=(2.0, 2.0, 2.0), origin=(-96.0, -64.0, -80.0), direction=np.eye(3), modality="SEG")

    bilat_dir = tmp_path / "solid_bilat"
    res = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=TOTALSEGMENTATOR_LABELS,
        out_dir=bilat_dir,
        patient_id="ST-C001",
        study_id="STUDY-C001",
        source_description="Centered synthetic kidneys",
        provenance_for_labels="ai_generated",
        insert_synthetic_stone=True,
        add_generic_centerlines=True,
    )
    assert validate_package_metadata(res["metadata"]) == []
    cl_doc = json.loads((bilat_dir / "centerlines.json").read_text(encoding="utf-8"))
    jsonschema.validate(cl_doc, json.loads(CENTERLINES_SCHEMA_PATH.read_text(encoding="utf-8")))

    for side, kname in (("right", "kidney_right"), ("left", "kidney_left")):
        kmesh = trimesh.load(bilat_dir / f"{kname}.glb", force="mesh")
        hub_glb = [l for l in cl_doc["sides"][side]["landmarks"] if l["name"] == "pelvis_hub"][0]["point_m"]
        assert bool(points_inside_mesh(kmesh, np.array(hub_glb, dtype=np.float64))[0]) is True
        unity_x = -hub_glb[0]
        if side == "right":
            assert unity_x > 0.0
        else:
            assert unity_x < 0.0

    # 2. Single kidney only (kidney_right omitted): centerlines.json skips right side and metadata records not_available
    left_only_mask = Volume(
        np.where(kl, 3, 0).astype(np.int32),
        spacing=(2.0, 2.0, 2.0),
        origin=(-96.0, -64.0, -80.0),
        direction=np.eye(3),
        modality="SEG",
    )
    single_dir = tmp_path / "single_left"
    res_single = build_patient_model_package(
        volume=vol,
        labelmap_volume=left_only_mask,
        label_names=TOTALSEGMENTATOR_LABELS,
        out_dir=single_dir,
        patient_id="ST-C002",
        study_id="STUDY-C002",
        source_description="Left kidney only",
        provenance_for_labels="ai_generated",
        insert_synthetic_stone=False,
        add_generic_centerlines=True,
    )
    assert validate_package_metadata(res_single["metadata"]) == []
    cl_single = json.loads((single_dir / "centerlines.json").read_text(encoding="utf-8"))
    assert list(cl_single["sides"].keys()) == ["left"]
    na_types = {item["type"] for item in res_single["metadata"]["not_available"]}
    assert "centerlines_right" in na_types
    assert any("kidney_right is missing" in n for n in res_single["metadata"]["alignment_notices"])


def test_centroid_unity_m_and_glb_recomputation(tmp_path: Path) -> None:
    # 1. Centered spherical bilateral kidneys (verify left -> -X, right -> +X and <1 mm GLB match)
    shape = (80, 64, 96)
    ct_data = np.full(shape, -100.0, dtype=np.float32)
    mask_data = np.zeros(shape, dtype=np.int32)
    zz, yy, xx = np.ogrid[:80, :64, :96]
    kr = ((xx - 26) ** 2 + (yy - 32) ** 2 + (zz - 40) ** 2) <= 10**2
    kl = ((xx - 70) ** 2 + (yy - 32) ** 2 + (zz - 40) ** 2) <= 10**2
    mask_data[kr] = 2  # kidney_right (+X in Unity)
    mask_data[kl] = 3  # kidney_left (-X in Unity)
    vol = Volume(ct_data, spacing=(2.0, 2.0, 2.0), origin=(-96.0, -64.0, -80.0), direction=np.eye(3), modality="CT")
    mask = Volume(mask_data, spacing=(2.0, 2.0, 2.0), origin=(-96.0, -64.0, -80.0), direction=np.eye(3), modality="SEG")

    centered_dir = tmp_path / "centered_pkg"
    res_centered = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=TOTALSEGMENTATOR_LABELS,
        out_dir=centered_dir,
        patient_id="ST-C010",
        study_id="STUDY-C010",
        source_description="Uploaded CT via SurgiTwin Console; mask source: TotalSegmentator AI",
        provenance_for_labels="ai_generated",
        insert_synthetic_stone=True,
        add_generic_centerlines=False,
    )
    meta_c = res_centered["metadata"]
    assert validate_package_metadata(meta_c) == []
    by_id_c = {s["id"]: s for s in meta_c["structures"]}
    assert set(by_id_c.keys()) == {"kidney_right", "kidney_left", "stone_001"}
    for sid, st_entry in by_id_c.items():
        cu = np.asarray(st_entry["measurements"]["centroid_unity_m"], dtype=np.float64)
        assert cu.shape == (3,)
        glb_mesh = trimesh.load(centered_dir / st_entry["file"], force="mesh")
        unity_from_surf = np.array([-glb_mesh.centroid[0], glb_mesh.centroid[1], glb_mesh.centroid[2]], dtype=np.float64)
        unity_from_vmean = np.column_stack((-glb_mesh.vertices[:, 0], glb_mesh.vertices[:, 1], glb_mesh.vertices[:, 2])).mean(axis=0)
        assert np.linalg.norm(unity_from_surf - cu) * 1000.0 < 1.0, f"{sid} surf mismatch"
        assert np.linalg.norm(unity_from_vmean - cu) * 1000.0 < 1.0, f"{sid} vmean mismatch"
    assert by_id_c["kidney_left"]["measurements"]["centroid_unity_m"][0] < 0.0
    assert by_id_c["kidney_right"]["measurements"]["centroid_unity_m"][0] > 0.0

    # 2. KiTS23 sample (volume mode with generic centerlines + path mode without)
    if not SAMPLE_CT.is_file() or not SAMPLE_MASK.is_file():
        pytest.skip("KiTS23 sample not present under data/sample")

    kits_vol = load_nifti(SAMPLE_CT)
    kits_mask, _, _ = load_and_align_mask(SAMPLE_MASK, kits_vol, label_names=KITS23_LABELS)
    kits_nav_dir = tmp_path / "kits_nav_centroid"
    res_kits_nav = build_patient_model_package(
        volume=kits_vol,
        labelmap_volume=kits_mask,
        label_names=KITS23_LABELS,
        out_dir=kits_nav_dir,
        patient_id="ST-K064",
        study_id="STUDY-K064",
        source_description="KiTS23 case_00064 sample via SurgiTwin Console; mask source: expert annotation",
        provenance_for_labels="expert_annotation",
        insert_synthetic_stone=True,
        add_generic_centerlines=True,
    )
    meta_kn = res_kits_nav["metadata"]
    assert validate_package_metadata(meta_kn) == []
    by_id_kn = {s["id"]: s for s in meta_kn["structures"]}
    assert set(by_id_kn.keys()) == {"kidney_right", "kidney_left", "tumor", "cyst", "stone_001"}
    print("\nKiTS23 Unity centroid verification (metadata centroid_unity_m vs GLB (-x, y, z)):")
    for sid in ("kidney_right", "kidney_left", "tumor", "cyst", "stone_001"):
        st_entry = by_id_kn[sid]
        cu = np.asarray(st_entry["measurements"]["centroid_unity_m"], dtype=np.float64)
        cm = np.asarray(st_entry["measurements"]["centroid_mm"], dtype=np.float64)
        expected_from_ras = np.array([cm[0], cm[2], cm[1]], dtype=np.float64) * 0.001
        assert np.linalg.norm(cu - expected_from_ras) * 1000.0 < 0.01
        glb_mesh = trimesh.load(kits_nav_dir / st_entry["file"], force="mesh")
        unity_from_glb = np.array([-glb_mesh.centroid[0], glb_mesh.centroid[1], glb_mesh.centroid[2]], dtype=np.float64)
        diff_mm = float(np.linalg.norm(unity_from_glb - cu) * 1000.0)
        print(f"  {sid}: metadata={cu.tolist()} glb_unity={[round(float(x), 6) for x in unity_from_glb]} diff_mm={diff_mm:.6f}")
        assert diff_mm < 1.0

    # Centered relative to model_centroid_m: kidney_left is -X, kidney_right is +X
    mc_x = meta_kn["coordinate_system"]["model_centroid_m"][0]
    assert by_id_kn["kidney_left"]["measurements"]["centroid_unity_m"][0] - mc_x < 0.0
    assert by_id_kn["kidney_right"]["measurements"]["centroid_unity_m"][0] - mc_x > 0.0

    # KiTS23 path mode also emits centroid_unity_m for every structure including synthetic stone
    kits_path_dir = tmp_path / "kits_path_centroid"
    res_kits_path = build_patient_model_package(
        ct_path=SAMPLE_CT,
        mask_path=SAMPLE_MASK,
        out_dir=kits_path_dir,
        insert_synthetic_stone=True,
    )
    assert validate_package_metadata(res_kits_path["metadata"]) == []
    for st_entry in res_kits_path["metadata"]["structures"]:
        assert "centroid_unity_m" in st_entry["measurements"]
        assert len(st_entry["measurements"]["centroid_unity_m"]) == 3


def test_honest_data_warning_and_limitations_with_and_without_centerlines(tmp_path: Path) -> None:
    shape = (48, 48, 48)
    ct_data = np.full(shape, -100.0, dtype=np.float32)
    mask_data = np.zeros(shape, dtype=np.int32)
    zz, yy, xx = np.ogrid[:48, :48, :48]
    mask_data[((xx - 14) ** 2 + (yy - 24) ** 2 + (zz - 24) ** 2) <= 7**2] = 2
    mask_data[((xx - 34) ** 2 + (yy - 24) ** 2 + (zz - 24) ** 2) <= 7**2] = 3
    vol = Volume(ct_data, spacing=(2.0, 2.0, 2.0), origin=(-48.0, -48.0, -48.0), direction=np.eye(3), modality="CT")
    mask = Volume(mask_data, spacing=(2.0, 2.0, 2.0), origin=(-48.0, -48.0, -48.0), direction=np.eye(3), modality="SEG")

    # Case A: add_generic_centerlines=True, insert_synthetic_stone=True
    res_nav = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=TOTALSEGMENTATOR_LABELS,
        out_dir=tmp_path / "nav_syn",
        patient_id="ST-W001",
        study_id="STUDY-W001",
        source_description="Uploaded CT via SurgiTwin Console; mask source: TotalSegmentator AI",
        provenance_for_labels="ai_generated",
        insert_synthetic_stone=True,
        add_generic_centerlines=True,
    )["metadata"]
    assert validate_package_metadata(res_nav) == []
    lim_blob = " ".join(res_nav["limitations"])
    dw = res_nav["data_warning"]
    assert "there is no ureter or urinary lumen" not in dw.lower()
    assert "there is no ureter or urinary lumen" not in lim_blob.lower()
    assert "no ureter, renal pelvis, or calyces" not in lim_blob.lower()
    for text in (dw, lim_blob):
        assert "ai_generated" in text
        assert "SYNTHETIC" in text
        assert "GENERIC PLACEHOLDER" in text
        assert "centerlines only, no lumen mesh, radii not measured" in text
        assert "not derived from the CT" in text
    assert {item["type"] for item in res_nav["not_available"]} == {"ureter", "renal_pelvis", "calyx"}

    # Case B: add_generic_centerlines=True, insert_synthetic_stone=False
    res_nav_nostone = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=TOTALSEGMENTATOR_LABELS,
        out_dir=tmp_path / "nav_nostone",
        patient_id="ST-W002",
        study_id="STUDY-W002",
        source_description="Uploaded CT via SurgiTwin Console; mask source: expert annotation",
        provenance_for_labels="expert_annotation",
        insert_synthetic_stone=False,
        add_generic_centerlines=True,
    )["metadata"]
    assert "there is no ureter or urinary lumen" not in res_nav_nostone["data_warning"].lower()
    assert "expert_annotation" in res_nav_nostone["data_warning"]
    assert "GENERIC PLACEHOLDER" in res_nav_nostone["data_warning"]
    assert "stone_001" not in res_nav_nostone["data_warning"]

    # Case C: add_generic_centerlines=False preserves old wording
    res_old = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=TOTALSEGMENTATOR_LABELS,
        out_dir=tmp_path / "old_syn",
        patient_id="ST-W003",
        study_id="STUDY-W003",
        source_description="Uploaded CT via SurgiTwin Console; mask source: TotalSegmentator AI",
        provenance_for_labels="ai_generated",
        insert_synthetic_stone=True,
        add_generic_centerlines=False,
    )["metadata"]
    assert "there is no ureter or urinary lumen" in res_old["data_warning"].lower()
    assert "no ureter, renal pelvis, or calyces" in " ".join(res_old["limitations"]).lower()


def test_app_source_description_clean_and_never_mentions_kits23_for_uploaded_ct() -> None:
    at = AppTest.from_file(str(KITS_DIR / "app.py"), default_timeout=60)
    at.session_state["volume"] = Volume(
        np.full((16, 16, 16), -100.0, dtype=np.float32),
        spacing=(2.0, 2.0, 2.0),
        origin=(-16.0, -16.0, -16.0),
        direction=np.eye(3),
        modality="CT",
    )
    at.session_state["loaded_source_key"] = ("nifti", "uploaded_es_scan.nii.gz", 123)
    at.session_state["input_filename"] = "uploaded_es_scan.nii.gz"
    at.run()

    src_default = at.session_state["sim_source_desc"]
    assert "uploaded_es" not in src_default
    assert "KiTS23" not in src_default
    assert src_default == "Uploaded CT via SurgiTwin Console; mask source: uploaded segmentation mask"

    # Even picking expert_annotation ("Reference annotation (e.g. KiTS23)") on uploaded CT must NOT emit KiTS23
    [s for s in at.selectbox if s.label == "Mask provenance (required)"][0].select(
        "Reference annotation (e.g. KiTS23)"
    ).run()
    src_expert = at.session_state["sim_source_desc"]
    assert "KiTS23" not in src_expert
    assert src_expert == "Uploaded CT via SurgiTwin Console; mask source: expert annotation"

    [s for s in at.selectbox if s.label == "Mask provenance (required)"][0].select(
        "AI model output (e.g. TotalSegmentator)"
    ).run()
    assert at.session_state["sim_source_desc"] == "Uploaded CT via SurgiTwin Console; mask source: TotalSegmentator AI"

    # Only when the bundled KiTS23 sample is loaded does source_description mention KiTS23
    at.session_state["loaded_source_key"] = ("sample", "imaging.nii.gz", 456)
    at.run()
    assert at.session_state["sim_source_desc"] == (
        "KiTS23 case_00064 sample via SurgiTwin Console; mask source: TotalSegmentator AI"
    )

