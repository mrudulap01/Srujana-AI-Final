"""End-to-end tests for the integrated SurgiTwin Web UI (HTML + FastAPI + team_m1 + exports)."""

from __future__ import annotations

import io
from pathlib import Path
import sys
import zipfile

_ROOT = Path(__file__).resolve().parents[1]
if str(_ROOT) not in sys.path:
    sys.path.insert(0, str(_ROOT))

from fastapi.testclient import TestClient
import pytest
import requests

import web_app
from tests.test_simulator_console import SAMPLE_CT, SAMPLE_MASK, live_m1_backend  # noqa: F401


def test_web_ui_html_has_no_simulation_tab_and_serves_ok():
    with TestClient(web_app.app) as tc:
        r = tc.get("/")
        assert r.status_code == 200
        html = r.text
        assert "SurgiTwin" in html
        assert 'id="v-sim"' not in html
        assert 'data-v="sim"' not in html
        assert 'id="pub-stone-warn"' not in html
        assert 'id="pub-rad"' not in html
        assert 'id="i-name"' in html
        assert 'id="i-disease"' in html
        assert 'id="v-publish"' in html
        assert 'id="v-reports"' in html


def test_web_ui_end_to_end_patient_ct_publish_and_report_exports(live_m1_backend, tmp_path: Path, monkeypatch):
    monkeypatch.setattr(web_app, "SETTINGS_PATH", tmp_path / "ui_settings.json")
    f9_dir = tmp_path / "f9_logs"
    f9_dir.mkdir(parents=True, exist_ok=True)
    monkeypatch.setenv("SURGITWIN_F9_LOG_DIR", str(f9_dir))
    web_app.STATE.settings["backend_url"] = live_m1_backend
    web_app.STATE.settings["backend_api_key"] = "svc-key"

    with TestClient(web_app.app) as tc:
        # 1. Health & Settings roundtrip
        h = tc.get("/api/ui/health")
        assert h.status_code == 200
        assert h.json()["backend_online"] is True

        sr = tc.post("/api/ui/settings", json={"name": "Dr. Test", "theme": "dark", "q": 2})
        assert sr.status_code == 200 and sr.json()["settings"]["name"] == "Dr. Test"

        # 2. Register patient with Name, Age, Sex, Disease only
        pr = tc.post(
            "/api/ui/patients",
            json={
                "patient_id": "ST-WEB01",
                "display_name": "Patient WebOne",
                "age_years": 49,
                "sex": "male",
                "disease": "Left mid-calyceal nephrolithiasis",
            },
        )
        assert pr.status_code == 200, pr.text
        assert pr.json()["patient"]["patient_id"] == "ST-WEB01"
        assert pr.json()["patient"]["profile"]["display_name"] == "Patient WebOne"
        assert pr.json()["patient"]["profile"]["disease"] == "Left mid-calyceal nephrolithiasis"
        assert pr.json()["study"]["study_id"] == "STUDY-WEB01"

        # Annotation-only upload without CT returns crisp 400 (never 500)
        web_app.STATE.volume = None
        bad_up = tc.post(
            "/api/ui/upload-ct",
            data={"patient_id": "ST-WEB01", "study_id": "STUDY-WEB01"},
            files=[("files", ("cyst_instance-1_annotation-1.nii.gz", b"not-a-ct", "application/gzip"))],
        )
        assert bad_up.status_code == 400

        # 3. Upload CT + segmentation mask (or load sample if bundled) & verify 3D meshes + MPR + exports
        if SAMPLE_CT.is_file() and SAMPLE_MASK.is_file():
            files = [
                ("files", ("imaging.nii.gz", SAMPLE_CT.read_bytes(), "application/gzip")),
                ("files", ("segmentation.nii.gz", SAMPLE_MASK.read_bytes(), "application/gzip")),
            ]
            up = tc.post(
                "/api/ui/upload-ct",
                data={"patient_id": "ST-WEB01", "study_id": "STUDY-WEB01", "smoothing_iters": "4", "decimate_ratio": "0.7"},
                files=files,
            )
            assert up.status_code == 200, up.text
            assert up.json()["reconstruction"]["has_meshes"] is True

            # MPR PNG slice aspect ratio check for axial, coronal, sagittal
            from PIL import Image as _PilImg
            for plane in ("axial", "coronal", "sagittal"):
                sl = tc.get(f"/api/ui/ct-slice?plane={plane}")
                assert sl.status_code == 200 and sl.content[:4] == b"\x89PNG"
                im = _PilImg.open(io.BytesIO(sl.content))
                assert im.height >= 180 and im.width >= 180

            # 3D mesh JSON for Three.js viewer
            m_active = tc.get("/api/ui/model-meshes?source=active")
            assert m_active.status_code == 200 and len(m_active.json()["meshes"]) >= 1

            # Downloadable active exports
            assert tc.get("/api/ui/export/glb").content[:4] == b"glTF"
            assert zipfile.is_zipfile(io.BytesIO(tc.get("/api/ui/export/zip_stl").content))

            # 4. Publish Contract 3 package to team_m1 backend -> Unity
            pub = tc.post(
                "/api/ui/publish",
                json={
                    "patient_id": "ST-WEB01",
                    "study_id": "STUDY-WEB01",
                    "provenance": "expert_annotation",
                    "source_description": "KiTS23 web e2e test",
                    "insert_synthetic_stone": True,
                    "add_generic_centerlines": True,
                    "stone_calyx": "middle",
                    "include_tumor": True,
                    "include_cyst": True,
                },
            )
            assert pub.status_code == 200, pub.text
            model_id = pub.json()["published"]["model_id"]
            assert model_id.startswith("MODEL-")

            # Published model can be inspected in 3D Viewer directly from backend
            m_be = tc.get(f"/api/ui/model-meshes?model_id={model_id}")
            assert m_be.status_code == 200 and len(m_be.json()["meshes"]) >= 1

        # 5. Simulate Unity session recording events + F9 local JSON -> Reports + PDF/DOCX/XLSX downloads
        headers = {"X-API-Key": "svc-key"}
        base = live_m1_backend
        s_resp = requests.post(f"{base}/api/sessions", json={"study_id": "STUDY-WEB01", "procedure": "RIRS"}, headers=headers, timeout=10)
        assert s_resp.status_code == 201, s_resp.text
        sid = s_resp.json()["session_id"]

        evs = [
            {"event_type": "instrument_insertion", "timestamp": "2026-12-17T12:00:00Z", "instrument_id": "ureteroscope_01", "position": [0.0, 0.0, 0.02], "event_parameters": {}},
            {"event_type": "collision", "timestamp": "2026-12-17T12:00:02Z", "instrument_id": "ureteroscope_01", "position": [0.0, 0.0, 0.05], "event_parameters": {}},
            {"event_type": "laser_activation", "timestamp": "2026-12-17T12:00:04Z", "instrument_id": "laser_01", "position": [0.0, 0.0, 0.08], "event_parameters": {"configured_energy_j": 1.0, "frequency_hz": 10}},
            {"event_type": "laser_deactivation", "timestamp": "2026-12-17T12:00:07Z", "instrument_id": "laser_01", "position": [0.0, 0.0, 0.08], "event_parameters": {"pulse_count": 30, "delivered_energy_j": 30.0}},
            {"event_type": "fragment_generation", "timestamp": "2026-12-17T12:00:08Z", "instrument_id": "stone_001", "position": [0.0, 0.0, 0.08], "event_parameters": {"fragment_id": "F1", "volume_mm3": 12.5}},
            {"event_type": "fragment_retrieval", "timestamp": "2026-12-17T12:00:12Z", "instrument_id": "basket_01", "position": [0.0, 0.0, 0.01], "event_parameters": {"fragment_id": "F1", "volume_mm3": 12.5}},
        ]
        assert requests.post(f"{base}/api/sessions/{sid}/events", json=evs, headers=headers, timeout=10).status_code == 201
        assert requests.post(f"{base}/api/sessions/{sid}/end", headers=headers, timeout=10).status_code == 200

        # Create a matching F9 local session JSON archive referencing STUDY-WEB01 / matching current UTC
        import datetime as _dt
        import json as _json
        f9_sample = {
            "schema_version": "1.0",
            "created_utc": _dt.datetime.now(_dt.timezone.utc).isoformat(),
            "duration_s": 15.0,
            "summary": {"collision_count": 1, "laser_pulse_count": 30, "fragments_retrieved": 1, "note": "F9 test STUDY-WEB01"},
            "trajectory": [{"time_s": 0.0, "position": [0.0, 0.0, 0.02], "rotation": [0, 0, 0, 1], "depth_m": 0.02, "articulation_deg": 0.0, "path": "main"}],
            "events": [{"time_s": 12.0, "event_type": "fragment_retrieval", "instrument_id": "basket_01", "position": [0.0, 0.0, 0.01], "parameters": {"fragment_id": "F1"}}],
        }
        f9_path = f9_dir / "surgitwin_m4_session_ST-WEB01.json"
        f9_path.write_text(_json.dumps(f9_sample), encoding="utf-8")

        reps = tc.get("/api/ui/reports")
        assert reps.status_code == 200
        assert any(it["session_id"] == sid for it in reps.json()["items"])

        det = tc.get(f"/api/ui/reports/{sid}")
        assert det.status_code == 200
        assert det.json()["report"]["summary"]["laser_pulse_count"] == 30
        assert det.json()["report"]["summary"]["fragments_retrieved"] == 1
        assert det.json()["has_f9_log"] is True

        pdf = tc.get(f"/api/ui/reports/{sid}/download?fmt=pdf")
        assert pdf.status_code == 200 and pdf.content[:5] == b"%PDF-"

        docx = tc.get(f"/api/ui/reports/{sid}/download?fmt=docx")
        assert docx.status_code == 200
        with zipfile.ZipFile(io.BytesIO(docx.content)) as zf:
            xml = zf.read("word/document.xml").decode("utf-8")
            assert sid in xml and "fragment_retrieval" in xml and "Session Log JSON" in xml

        xlsx = tc.get(f"/api/ui/reports/{sid}/download?fmt=xlsx")
        assert xlsx.status_code == 200
        with zipfile.ZipFile(io.BytesIO(xlsx.content)) as zf:
            s1 = zf.read("xl/worksheets/sheet1.xml").decode("utf-8")
            s2 = zf.read("xl/worksheets/sheet2.xml").decode("utf-8")
            s3 = zf.read("xl/worksheets/sheet3.xml").decode("utf-8")
            assert sid in s1 and "fragment_retrieval" in s2 and "main" in s3

        # 6. Complete Delete Patient removes DB records AND local F9 log file
        d = tc.delete("/api/ui/patients/ST-WEB01")
        assert d.status_code == 200, d.text
        assert d.json()["deleted"] is True
        assert not f9_path.exists()
        st_after = tc.get("/api/ui/state").json()
        assert not any(p["patient_id"] == "ST-WEB01" for p in st_after["patients"])
