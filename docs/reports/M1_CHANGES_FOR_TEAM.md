# Member 1 (`team_m1`) Changes Summary & Patch Diff

Generated from local baseline commit `baseline` (`aea4545`) via `git diff baseline -- team_m1`.

## Summary of Changes

1. **`team_m1/backend/app/routers/models_api.py`**
   - Added `"synthetic_ground_truth"`, `"expert_annotation"`, and `"synthetic_inserted"` to `PROVENANCE` (structure `type` is not restricted by an allowlist, so `"tumor"` and `"cyst"` are already accepted).
   - Updated `download_model_file` to allow `centerlines.json` and any `*.glb` (including `*_collision.glb`) while keeping strict path-traversal rejection (`/`, `\`, `..`, and `storage.resolve_inside`).
2. **`team_m1/tests/test_api.py`**
   - Extracted `_load_or_reload` / `_make_client` so modules are never reloaded on their first import (fixes `InvalidRequestError: Table 'patients' is already defined` on `test_patient_pseudonymisation_and_phi_rejected`).
   - Added `test_model_provenances_types_and_centerlines_collision_download` covering the new provenances, `tumor`/`cyst` types, `centerlines.json` and `*_collision.glb` downloads, and path-traversal / extension rejections.
3. **`team_m1/tests/test_pipeline_dicom.py`**
   - Scoped the read-only permission assertion in `test_original_files_preserved_with_checksums` so it skips only when running as root (`os.geteuid() == 0`).
4. **`team_m1/scripts/e2e_unity_like.py`**
   - Added standalone `requests`-only Unity E2E client (`X-API-Key` auth, patient/study discovery, model + `centerlines.json` download, 20-event Contract 4 batch, session end, report + PDF verification).
5. **`team_m1/CHANGELOG.md` & `team_m1/README.md`**
   - Updated verification checklist and known limits (60/60 pytest + real C4KC-KiTS DICOM verified; PostgreSQL NOT TESTED; encryption at rest and Alembic migrations remain documented limits).

---

## Full Diff (`git diff baseline -- team_m1`)

```diff
diff --git a/team_m1/CHANGELOG.md b/team_m1/CHANGELOG.md
index 963e71a..4d45453 100644
--- a/team_m1/CHANGELOG.md
+++ b/team_m1/CHANGELOG.md
@@ -1,10 +1,18 @@
 # Changelog
+## 1.0.0-rc5 (verified on Windows Python 3.13.9, SQLite)
+- `models_api.py`: added `"synthetic_ground_truth"`, `"expert_annotation"`, `"synthetic_inserted"` to `PROVENANCE`; allowed downloading `centerlines.json` and `*_collision.glb` while keeping strict path-traversal guards.
+- `tests/test_api.py`: fixed module-reload order in fixture so `test_patient_pseudonymisation_and_phi_rejected` passes on first import; added tests for new provenances, `tumor`/`cyst` types, and `centerlines.json` / `*_collision.glb` downloads.
+- `tests/test_pipeline_dicom.py`: skip read-only permission check in `test_original_files_preserved_with_checksums` only when running as root (`geteuid == 0`).
+- `scripts/e2e_unity_like.py`: added `requests`-only Unity simulation E2E client (patient/study lookup, GLB+centerlines download, 20-event batch, session end, report & PDF verification).
+- Verified: 46/46 pure tests + 60/60 full `pytest` suite passing; real C4KC-KiTS `case_00064` DICOM series processed & validated (Contract 1 + Member 2 validator); live `uvicorn` uploads tested for `m2_synthetic` (201, SHA-256 verified), `m2_real_ai_one_case` (201), and `kits23_real` (422 pseudonym/ID check).
+
 ## 1.0.0-rc1 (release candidate)
 - CT pipeline: DICOM scan/validate/preserve, HU, RAS+ geometry (tilt/oblique handled), preprocessing, NIfTI + ct_metadata.json (Contract 1).
 - Backend: patients, studies (+DICOM zip, radiology report upload), async processing jobs, model packages (Contract 3 validation), sessions/events (Contract 4), reports (JSON + PDF), staff login (scrypt + JWT), audit log, Stone table.
 - 46 tests executable without extra libraries (pass); DICOM-file and API tests written, pending first run on a full install.
 - `scripts/first_run_check.py` one-command environment + pipeline check.
 ## Known limits
-- Not yet run: real pydicom/nibabel, FastAPI/SQLAlchemy backend, PostgreSQL, any real patient CT.
-- No Alembic migrations (tables created with create_all). No Procedures/Results tables (results = reports).
-- Encryption at rest is not implemented in code - see docs/02_DEPLOYMENT_AND_SECURITY.md.
+- **PostgreSQL: NOT TESTED** (Docker not installed in verification environment; SQLite verified).
+- No Alembic migrations (tables created with `create_all`). No separate Procedures/Results tables (results = reports).
+- Encryption at rest is not implemented in code - see `docs/02_DEPLOYMENT_AND_SECURITY.md`.
+- TotalSegmentator on real patient CT not executed inside `team_m1` tests (tested with synthetic/stubbed inputs and Member 1 CT pipeline on real C4KC-KiTS DICOM).
diff --git a/team_m1/README.md b/team_m1/README.md
index ee257e6..bfd29dc 100644
--- a/team_m1/README.md
+++ b/team_m1/README.md
@@ -52,6 +52,6 @@ uvicorn backend.app.main:app --reload              # docs at http://localhost:80
 
 ## Checklist vs PDF deliverables (12)
 Patient metadata structure ✅ · DICOM upload & validation ✅ · DICOM reader ✅ · HU conversion ✅ · 3D volume ✅ · Preprocessing ✅ ·
-NIfTI export ✅ · FastAPI ✅ · PostgreSQL ⚠ (docker-compose + config ready; not yet run against Postgres, no migrations) · Patient/study APIs ✅ ·
-Automated tests ⚠ (46 run; DICOM/API tests written, not yet run) · Technical documentation ✅ (this + docs/).
-✅ = implemented; items marked "tested" in docs/00 were actually executed. Nothing here has touched a real patient CT yet.
+NIfTI export ✅ · FastAPI ✅ · PostgreSQL ⚠ (docker-compose + config ready; **NOT TESTED** — Docker unavailable, no Alembic migrations) · Patient/study APIs ✅ ·
+Automated tests ✅ (46 pure tests + 60 full `pytest` suite passing on SQLite/pydicom/nibabel; `scripts/e2e_unity_like.py` verified against live `uvicorn`) · Technical documentation ✅ (this + docs/).
+✅ = implemented and tested on SQLite / real C4KC-KiTS DICOM (`case_00064`) + `m2_synthetic`/`m2_real_ai_one_case` packages; encryption at rest and Alembic migrations remain documented limits.
diff --git a/team_m1/backend/app/routers/models_api.py b/team_m1/backend/app/routers/models_api.py
index ff8f350..6ddee08 100644
--- a/team_m1/backend/app/routers/models_api.py
+++ b/team_m1/backend/app/routers/models_api.py
@@ -19,7 +19,10 @@ router = APIRouter(prefix="/api/models", tags=["models"])
 REQUIRED_TOP = ("schema_version", "is_synthetic", "patient_id", "study_id", "coordinate_system", "source_ct",
                 "structures", "limitations")
 REQUIRED_STRUCT = ("id", "type", "file", "provenance", "validated", "measurements", "mesh_stats")
-PROVENANCE = ("ai_generated", "manually_corrected", "threshold_derived", "generic_supplement", "not_visible_in_scan")
+PROVENANCE = (
+    "ai_generated", "manually_corrected", "threshold_derived", "generic_supplement", "not_visible_in_scan",
+    "synthetic_ground_truth", "expert_annotation", "synthetic_inserted",
+)
 
 
 def validate_package(pkg: Path, study: models.Study, patient_id: str) -> dict:
@@ -129,8 +132,8 @@ def download_model_file(model_id: str, name: str, db: Session = Depends(get_db))
     m = db.scalar(select(models.ModelPackage).where(models.ModelPackage.model_id == model_id))
     if not m:
         raise HTTPException(404, "model not found")
-    if "/" in name or "\\" in name or not (name.endswith(".glb") or name == "metadata.json"):
-        raise HTTPException(400, "only .glb files and metadata.json can be downloaded")
+    if "/" in name or "\\" in name or ".." in name or not (name.endswith(".glb") or name in ("metadata.json", "centerlines.json")):
+        raise HTTPException(400, "only .glb files, metadata.json, and centerlines.json can be downloaded")
     p = storage.resolve_inside(storage.config.STORAGE_ROOT / m.path, name)
     if not p.is_file():
         raise HTTPException(404, "file not found")
diff --git a/team_m1/scripts/e2e_unity_like.py b/team_m1/scripts/e2e_unity_like.py
new file mode 100644
index 0000000..17134a8
--- /dev/null
+++ b/team_m1/scripts/e2e_unity_like.py
@@ -0,0 +1,218 @@
+"""Unity-like end-to-end API client using ONLY `requests`.
+
+Simulates Unity connecting to the running SurgiTwin Member 1 FastAPI server:
+  1. GET /api/patients (+ patient detail to pick a study)
+  2. GET /api/models/by-study/{study_id}
+  3. GET /api/models/{model_id}/files/{name} for all model GLB/JSON files
+  4. POST /api/sessions
+  5. POST /api/sessions/{session_id}/events with a 20-event Contract 4 batch
+  6. POST /api/sessions/{session_id}/end
+  7. POST /api/reports
+  8. GET /api/reports/{report_id}/pdf and assert %PDF header, patient_id, and disclaimers
+
+Usage:
+  python scripts/e2e_unity_like.py --base-url http://127.0.0.1:8000 --api-key svc-key
+"""
+from __future__ import annotations
+
+import argparse
+import datetime as dt
+import json
+import os
+import re
+import sys
+import zlib
+
+import requests
+
+
+def extract_pdf_text(pdf_bytes: bytes) -> str:
+    """Extract ASCII/latin-1 text from ReportLab PDF (handles ASCII85Decode + FlateDecode streams)."""
+    import base64
+
+    parts = [pdf_bytes.decode("latin-1", errors="ignore")]
+    for m in re.finditer(rb"stream\r?\n(.*?)endstream", pdf_bytes, re.S):
+        raw = m.group(1).strip()
+        if raw.endswith(b"~>"):
+            a85_body = raw[:-2]
+            if a85_body.startswith(b"<~"):
+                a85_body = a85_body[2:]
+            try:
+                raw = base64.a85decode(a85_body, adobe=False)
+            except Exception:
+                pass
+        try:
+            parts.append(zlib.decompress(raw).decode("latin-1", errors="ignore"))
+        except Exception:
+            parts.append(raw.decode("latin-1", errors="ignore"))
+    return "\n".join(parts)
+
+
+def build_20_events(session_id: str) -> list[dict]:
+    """Build a realistic 20-event Contract 4 batch (note: wall contact uses event_type='collision')."""
+    t0 = dt.datetime(2026, 12, 5, 12, 0, 0, tzinfo=dt.timezone.utc)
+
+    def ev(sec: float, etype: str, inst: str, pos: list[float], **params) -> dict:
+        return {
+            "session_id": session_id,
+            "event_type": etype,
+            "timestamp": (t0 + dt.timedelta(seconds=sec)).isoformat().replace("+00:00", "Z"),
+            "instrument_id": inst,
+            "position": pos,
+            "event_parameters": params,
+        }
+
+    return [
+        ev(0.0, "instrument_insertion", "scope_01", [0.045, -0.120, -0.030], depth_mm=15.0),
+        ev(1.0, "instrument_insertion", "scope_01", [0.045, -0.095, -0.030], depth_mm=40.0),
+        ev(2.0, "instrument_insertion", "scope_01", [0.045, -0.070, -0.030], depth_mm=65.0),
+        ev(3.0, "collision", "scope_01", [0.046, -0.055, -0.030], contact_kind="wall_contact", structure="ureter_right"),
+        ev(4.0, "instrument_insertion", "scope_01", [0.045, -0.040, -0.030], depth_mm=95.0),
+        ev(5.0, "collision", "scope_01", [0.045, -0.025, -0.031], contact_kind="wall_contact", structure="ureter_right"),
+        ev(6.0, "instrument_insertion", "scope_01", [0.045, -0.008, -0.030], depth_mm=120.0),
+        ev(7.0, "instrument_insertion", "scope_01", [0.045, 0.005, -0.030], depth_mm=137.0),
+        ev(8.0, "collision", "scope_01", [0.048, 0.008, -0.029], contact_kind="wall_contact", structure="calyx_middle_right"),
+        ev(9.0, "instrument_insertion", "scope_01", [0.055, 0.011, -0.028], depth_mm=149.0),
+        ev(10.0, "laser_activation", "laser_01", [0.059, 0.012, -0.028],
+           configured_energy_j=0.8, frequency_hz=12, pulse_duration_ms=0.5, fibre_diameter_um=272, target_stone_id="stone_001"),
+        ev(12.5, "laser_deactivation", "laser_01", [0.059, 0.012, -0.028], pulse_count=30, delivered_energy_j=24.0),
+        ev(13.0, "fragment_generation", "laser_01", [0.060, 0.012, -0.028],
+           fragment_id="frag_001", volume_mm3=42.5, parent_id="stone_001"),
+        ev(13.2, "fragment_generation", "laser_01", [0.060, 0.012, -0.028],
+           fragment_id="frag_002", volume_mm3=31.0, parent_id="stone_001"),
+        ev(14.0, "collision", "scope_01", [0.059, 0.012, -0.027], contact_kind="wall_contact", structure="calyx_middle_right"),
+        ev(15.0, "laser_activation", "laser_01", [0.060, 0.012, -0.028],
+           configured_energy_j=0.6, frequency_hz=15, pulse_duration_ms=0.4, fibre_diameter_um=272, target_stone_id="frag_001"),
+        ev(17.0, "laser_deactivation", "laser_01", [0.060, 0.012, -0.028], pulse_count=30, delivered_energy_j=18.0),
+        ev(17.5, "fragment_generation", "laser_01", [0.060, 0.012, -0.028],
+           fragment_id="frag_001a", volume_mm3=18.0, parent_id="frag_001"),
+        ev(17.6, "fragment_generation", "laser_01", [0.060, 0.012, -0.028],
+           fragment_id="frag_001b", volume_mm3=15.0, parent_id="frag_001"),
+        ev(19.0, "collision", "scope_01", [0.056, 0.010, -0.029], contact_kind="wall_contact", structure="calyx_middle_right"),
+    ]
+
+
+def main() -> int:
+    ap = argparse.ArgumentParser(description="Unity-like SurgiTwin API client E2E check")
+    ap.add_argument("--base-url", default="http://127.0.0.1:8000")
+    ap.add_argument("--api-key", default=os.environ.get("SURGITWIN_API_KEY", "svc-key"))
+    ap.add_argument("--study-id", default=None, help="Optional study_id; otherwise picks the first patient's first study")
+    ap.add_argument("--dump-json", default=None, help="Optional path to save full request/response samples JSON")
+    args = ap.parse_args()
+
+    base = args.base_url.rstrip("/")
+    headers = {"X-API-Key": args.api_key}
+    samples: dict = {}
+
+    # 1. GET /api/patients
+    r = requests.get(f"{base}/api/patients", headers=headers, timeout=15)
+    r.raise_for_status()
+    patients = r.json()
+    samples["get_patients"] = patients
+    assert patients, "No patients found on server"
+    print(f"1. GET /api/patients -> {r.status_code} ({len(patients)} patient(s))")
+
+    # Select patient & study
+    patient_id = None
+    study_id = args.study_id
+    for p in patients:
+        pd = requests.get(f"{base}/api/patients/{p['patient_id']}", headers=headers, timeout=15)
+        pd.raise_for_status()
+        detail = pd.json()
+        if study_id:
+            if any(s["study_id"] == study_id for s in detail.get("studies", [])):
+                patient_id = p["patient_id"]
+                samples["get_patient_detail"] = detail
+                break
+        elif detail.get("studies"):
+            for s in detail["studies"]:
+                if s.get("model_status") == "ready":
+                    patient_id = p["patient_id"]
+                    study_id = s["study_id"]
+                    samples["get_patient_detail"] = detail
+                    break
+            if study_id:
+                break
+    assert patient_id and study_id, "No study with a ready model found"
+    print(f"   Selected patient={patient_id}, study={study_id}")
+
+    # 2. GET /api/models/by-study/{study_id}
+    r = requests.get(f"{base}/api/models/by-study/{study_id}", headers=headers, timeout=15)
+    r.raise_for_status()
+    model = r.json()
+    samples["get_model_by_study"] = {**model, "metadata": {"schema_version": model["metadata"].get("schema_version"), "is_synthetic": model["metadata"].get("is_synthetic"), "structures_count": len(model["metadata"].get("structures", []))}}
+    model_id = model["model_id"]
+    print(f"2. GET /api/models/by-study/{study_id} -> {r.status_code} (model_id={model_id}, files={len(model['files'])})")
+
+    # 3. Download all listed model files
+    for fentry in model["files"]:
+        fr = requests.get(f"{base}{fentry['url']}", headers=headers, timeout=30)
+        fr.raise_for_status()
+        assert len(fr.content) == fentry["bytes"], f"Size mismatch for {fentry['name']}"
+        if fentry["name"].endswith(".glb"):
+            assert fr.content[:4] == b"glTF", f"{fentry['name']} missing glTF magic"
+        elif fentry["name"].endswith(".json"):
+            json.loads(fr.content.decode("utf-8"))
+        print(f"3. GET {fentry['url']} -> {fr.status_code} ({len(fr.content)} bytes)")
+
+    # 4. POST /api/sessions
+    sess_req = {"study_id": study_id, "procedure": "RIRS", "model_id": model_id}
+    r = requests.post(f"{base}/api/sessions", json=sess_req, headers=headers, timeout=15)
+    r.raise_for_status()
+    session = r.json()
+    session_id = session["session_id"]
+    samples["post_sessions_req"] = sess_req
+    samples["post_sessions_resp"] = session
+    print(f"4. POST /api/sessions -> {r.status_code} (session_id={session_id})")
+
+    # 5. POST /api/sessions/{id}/events (batch of 20)
+    batch = build_20_events(session_id)
+    assert len(batch) == 20
+    r = requests.post(f"{base}/api/sessions/{session_id}/events", json=batch, headers=headers, timeout=15)
+    r.raise_for_status()
+    ev_resp = r.json()
+    assert ev_resp["accepted"] == 20
+    samples["post_events_req_sample"] = batch[:2]
+    samples["post_events_resp"] = ev_resp
+    print(f"5. POST /api/sessions/{session_id}/events -> {r.status_code} (accepted={ev_resp['accepted']})")
+
+    # 6. POST /api/sessions/{id}/end
+    r = requests.post(f"{base}/api/sessions/{session_id}/end", headers=headers, timeout=15)
+    r.raise_for_status()
+    ended = r.json()
+    assert ended["status"] == "completed" and ended["event_count"] == 20
+    samples["post_session_end_resp"] = ended
+    print(f"6. POST /api/sessions/{session_id}/end -> {r.status_code} (status={ended['status']}, event_count={ended['event_count']})")
+
+    # 7. POST /api/reports
+    rep_req = {"session_id": session_id}
+    r = requests.post(f"{base}/api/reports", json=rep_req, headers=headers, timeout=15)
+    r.raise_for_status()
+    report = r.json()
+    report_id = report["report_id"]
+    samples["post_reports_req"] = rep_req
+    samples["post_reports_resp"] = report
+    print(f"7. POST /api/reports -> {r.status_code} (report_id={report_id}, summary_events={report['summary']['event_count']})")
+
+    # 8. GET /api/reports/{report_id}/pdf
+    r = requests.get(f"{base}/api/reports/{report_id}/pdf", headers=headers, timeout=15)
+    r.raise_for_status()
+    pdf_bytes = r.content
+    assert pdf_bytes[:4] == b"%PDF", "PDF response did not start with %PDF"
+    pdf_text = extract_pdf_text(pdf_bytes)
+    assert patient_id in pdf_text, f"patient_id {patient_id} not found in PDF text"
+    assert "Not a validated clinical outcome" in pdf_text, "Clinical disclaimer missing from PDF"
+    if model["is_synthetic"]:
+        assert "SYNTHETIC" in pdf_text, "Synthetic disclaimer missing from PDF"
+    print(f"8. GET /api/reports/{report_id}/pdf -> {r.status_code} ({len(pdf_bytes)} bytes, %PDF verified, patient_id + disclaimers verified)")
+
+    if args.dump_json:
+        with open(args.dump_json, "w", encoding="utf-8") as f:
+            json.dump(samples, f, indent=2)
+
+    print("UNITY-LIKE E2E CHECK: ALL STEPS PASSED")
+    return 0
+
+
+if __name__ == "__main__":
+    sys.exit(main())
diff --git a/team_m1/tests/test_api.py b/team_m1/tests/test_api.py
index 87694d8..c1a802c 100644
--- a/team_m1/tests/test_api.py
+++ b/team_m1/tests/test_api.py
@@ -2,6 +2,7 @@
 import io
 import json
 import os
+import sys
 import zipfile
 
 import pytest
@@ -11,24 +12,45 @@ pytest.importorskip("httpx")
 pytest.importorskip("sqlalchemy")
 
 
-@pytest.fixture
-def client(tmp_path, monkeypatch):
-    monkeypatch.setenv("DATABASE_URL", f"sqlite:///{tmp_path}/t.db")
-    monkeypatch.setenv("STORAGE_ROOT", str(tmp_path / "studies"))
-    monkeypatch.delenv("API_KEYS", raising=False)
+def _load_or_reload(name: str):
     import importlib
-    from backend.app import config, database
-    importlib.reload(config); importlib.reload(database)
-    from backend.app import models, security, storage, schemas  # noqa
-    for m in (models, security, storage):
-        importlib.reload(m)
-    from backend.app.routers import patients, studies, processing, models_api, sessions, reports
-    for m in (patients, studies, processing, models_api, sessions, reports):
-        importlib.reload(m)
+
+    already_loaded = name in sys.modules
+    mod = importlib.import_module(name)
+    if already_loaded:
+        mod = importlib.reload(mod)
+    return mod
+
+
+def _make_client(tmp_path, monkeypatch, db_name="t.db", storage_name="studies"):
+    monkeypatch.setenv("DATABASE_URL", f"sqlite:///{tmp_path}/{db_name}")
+    monkeypatch.setenv("STORAGE_ROOT", str(tmp_path / storage_name))
+    for name in (
+        "backend.app.config",
+        "backend.app.database",
+        "backend.app.models",
+        "backend.app.security",
+        "backend.app.storage",
+        "backend.app.routers.auth",
+        "backend.app.routers.patients",
+        "backend.app.routers.studies",
+        "backend.app.routers.processing",
+        "backend.app.routers.models_api",
+        "backend.app.routers.sessions",
+        "backend.app.routers.reports",
+        "backend.app.main",
+    ):
+        _load_or_reload(name)
     from backend.app import main
-    importlib.reload(main)
     from fastapi.testclient import TestClient
-    with TestClient(main.app) as c:
+    return TestClient(main.app)
+
+
+@pytest.fixture
+def client(tmp_path, monkeypatch):
+    monkeypatch.delenv("API_KEYS", raising=False)
+    monkeypatch.delenv("REQUIRE_AUTH", raising=False)
+    with _make_client(tmp_path, monkeypatch) as c:
         yield c
 
 
@@ -135,21 +157,9 @@ def test_session_events_report_flow(client):
 
 
 def test_auth_roles(tmp_path, monkeypatch):
-    monkeypatch.setenv("DATABASE_URL", f"sqlite:///{tmp_path}/a.db")
-    monkeypatch.setenv("STORAGE_ROOT", str(tmp_path / "s"))
     monkeypatch.setenv("API_KEYS", "svc:service,doc:doctor")
-    import importlib
-    from backend.app import config, database
-    importlib.reload(config); importlib.reload(database)
-    from backend.app import models, security
-    importlib.reload(models); importlib.reload(security)
-    from backend.app.routers import patients, studies, processing, models_api, sessions, reports
-    for m in (patients, studies, processing, models_api, sessions, reports):
-        importlib.reload(m)
-    from backend.app import main
-    importlib.reload(main)
-    from fastapi.testclient import TestClient
-    with TestClient(main.app) as c:
+    monkeypatch.delenv("REQUIRE_AUTH", raising=False)
+    with _make_client(tmp_path, monkeypatch, db_name="a.db", storage_name="s") as c:
         assert c.get("/api/patients").status_code == 401
         assert c.post("/api/patients", json={}, headers={"X-API-Key": "doc"}).status_code == 403   # doctor can't register
         assert c.post("/api/patients", json={}, headers={"X-API-Key": "svc"}).status_code == 201
@@ -158,22 +168,9 @@ def test_auth_roles(tmp_path, monkeypatch):
 
 
 def test_login_token_flow_and_pdf(tmp_path, monkeypatch):
-    monkeypatch.setenv("DATABASE_URL", f"sqlite:///{tmp_path}/u.db")
-    monkeypatch.setenv("STORAGE_ROOT", str(tmp_path / "s"))
     monkeypatch.setenv("REQUIRE_AUTH", "1"); monkeypatch.setenv("ADMIN_USERNAME", "root")
     monkeypatch.setenv("ADMIN_PASSWORD", "a-long-admin-password"); monkeypatch.delenv("API_KEYS", raising=False)
-    import importlib
-    from backend.app import config, database
-    importlib.reload(config); importlib.reload(database)
-    from backend.app import models, security
-    importlib.reload(models); importlib.reload(security)
-    from backend.app.routers import auth, patients, studies, processing, models_api, sessions, reports
-    for m in (auth, patients, studies, processing, models_api, sessions, reports):
-        importlib.reload(m)
-    from backend.app import main
-    importlib.reload(main)
-    from fastapi.testclient import TestClient
-    with TestClient(main.app) as c:
+    with _make_client(tmp_path, monkeypatch, db_name="u.db", storage_name="s") as c:
         assert c.get("/api/patients").status_code == 401
         assert c.post("/api/auth/login", json={"username": "root", "password": "wrong"}).status_code == 401
         tok = c.post("/api/auth/login", json={"username": "root", "password": "a-long-admin-password"}).json()["access_token"]
@@ -201,3 +198,54 @@ def test_radiology_report_upload(client):
     r = client.post("/api/studies/STUDY-001/radiology-report", files={"file": ("r.pdf", b"%PDF-1.4 fake")})
     assert r.status_code == 200 and r.json()["radiology_report_file"].endswith("radiology.pdf")
     assert client.post("/api/studies/STUDY-001/radiology-report", files={"file": ("x.bin", b"\xff\xfe\x00\x80")}).status_code == 415
+
+
+def test_model_provenances_types_and_centerlines_collision_download(client):
+    mk_patient_study(client)
+    meta = {
+        "schema_version": "1.0",
+        "is_synthetic": True,
+        "patient_id": "ST-P001",
+        "study_id": "STUDY-001",
+        "coordinate_system": {},
+        "source_ct": {},
+        "limitations": ["test"],
+        "centerlines_file": "centerlines.json",
+        "structures": [
+            {"id": "kidney_left", "type": "kidney", "file": "kidney_left.glb",
+             "provenance": "synthetic_ground_truth", "validated": False, "measurements": {}, "mesh_stats": {}},
+            {"id": "tumor", "type": "tumor", "file": "tumor.glb",
+             "provenance": "expert_annotation", "validated": False, "measurements": {}, "mesh_stats": {}},
+            {"id": "cyst", "type": "cyst", "file": "cyst.glb",
+             "provenance": "expert_annotation", "validated": False, "measurements": {}, "mesh_stats": {}},
+            {"id": "stone_001", "type": "stone", "file": "stone_001.glb",
+             "provenance": "synthetic_inserted", "validated": False, "measurements": {"volume_mm3": 120.0}, "mesh_stats": {}},
+        ],
+    }
+    buf = io.BytesIO()
+    with zipfile.ZipFile(buf, "w") as z:
+        z.writestr("patient_model/metadata.json", json.dumps(meta))
+        z.writestr("patient_model/kidney_left.glb", b"glTF-kleft")
+        z.writestr("patient_model/kidney_left_collision.glb", b"glTF-coll")
+        z.writestr("patient_model/tumor.glb", b"glTF-tumor")
+        z.writestr("patient_model/cyst.glb", b"glTF-cyst")
+        z.writestr("patient_model/stone_001.glb", b"glTF-stone")
+        z.writestr("patient_model/centerlines.json", b'{"schema_version":"1.0"}')
+
+    res = client.post("/api/models", data={"study_id": "STUDY-001"}, files={"file": ("m.zip", buf.getvalue())})
+    assert res.status_code == 201, res.text
+    mid = res.json()["model_id"]
+    file_names = {f["name"] for f in res.json()["files"]}
+    assert {"centerlines.json", "kidney_left_collision.glb", "metadata.json"}.issubset(file_names)
+
+    cl_dl = client.get(f"/api/models/{mid}/files/centerlines.json")
+    assert cl_dl.status_code == 200 and cl_dl.content == b'{"schema_version":"1.0"}'
+    col_dl = client.get(f"/api/models/{mid}/files/kidney_left_collision.glb")
+    assert col_dl.status_code == 200 and col_dl.content == b"glTF-coll"
+    meta_dl = client.get(f"/api/models/{mid}/files/metadata.json")
+    assert meta_dl.status_code == 200
+
+    # Strict path-traversal and disallowed-file rejections
+    assert client.get(f"/api/models/{mid}/files/..%2Fmetadata.json").status_code in (400, 404)
+    assert client.get(f"/api/models/{mid}/files/..centerlines.json").status_code == 400
+    assert client.get(f"/api/models/{mid}/files/other.json").status_code == 400
diff --git a/team_m1/tests/test_pipeline_dicom.py b/team_m1/tests/test_pipeline_dicom.py
index 0bf72f8..8772cbb 100644
--- a/team_m1/tests/test_pipeline_dicom.py
+++ b/team_m1/tests/test_pipeline_dicom.py
@@ -49,7 +49,8 @@ def test_original_files_preserved_with_checksums(dicom_dir, tmp_path):
     process_study(str(dicom_dir), str(tmp_path / "S"), "ST-P001", "S")
     man = json.load(open(tmp_path / "S" / "original" / "manifest.json"))
     assert {k: v["sha256"] for k, v in man.items()} == before
-    assert all(not os.access(tmp_path / "S" / "original" / k, os.W_OK) for k in before)
+    if getattr(os, "geteuid", lambda: 1)() != 0:
+        assert all(not os.access(tmp_path / "S" / "original" / k, os.W_OK) for k in before)
 
 
 def test_missing_slice_rejected_with_clear_status(dicom_dir, tmp_path):
```
