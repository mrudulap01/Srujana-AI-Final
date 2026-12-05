"""API tests (FastAPI TestClient). Needs fastapi, httpx, sqlalchemy, pydantic (skipped otherwise)."""
import io
import json
import os
import sys
import zipfile

import pytest

pytest.importorskip("fastapi")
pytest.importorskip("httpx")
pytest.importorskip("sqlalchemy")


def _load_or_reload(name: str):
    import importlib

    already_loaded = name in sys.modules
    mod = importlib.import_module(name)
    if already_loaded:
        mod = importlib.reload(mod)
    return mod


def _make_client(tmp_path, monkeypatch, db_name="t.db", storage_name="studies"):
    monkeypatch.setenv("DATABASE_URL", f"sqlite:///{tmp_path}/{db_name}")
    monkeypatch.setenv("STORAGE_ROOT", str(tmp_path / storage_name))
    for name in (
        "backend.app.config",
        "backend.app.database",
        "backend.app.models",
        "backend.app.security",
        "backend.app.storage",
        "backend.app.routers.auth",
        "backend.app.routers.patients",
        "backend.app.routers.studies",
        "backend.app.routers.processing",
        "backend.app.routers.models_api",
        "backend.app.routers.sessions",
        "backend.app.routers.reports",
        "backend.app.main",
    ):
        _load_or_reload(name)
    from backend.app import main
    from fastapi.testclient import TestClient
    return TestClient(main.app)


@pytest.fixture
def client(tmp_path, monkeypatch):
    monkeypatch.delenv("API_KEYS", raising=False)
    monkeypatch.delenv("REQUIRE_AUTH", raising=False)
    with _make_client(tmp_path, monkeypatch) as c:
        yield c


def mk_patient_study(c, pid="ST-P001", sid="STUDY-001"):
    assert c.post("/api/patients", json={"patient_id": pid}).status_code == 201
    r = c.post("/api/studies", json={"patient_id": pid, "study_id": sid, "scan_date": "2026-10-20"})
    assert r.status_code == 201, r.text
    return r.json()


def pkg_zip(patient="ST-P001", study="STUDY-001", with_file=True, bad_prov=False):
    meta = {"schema_version": "1.0", "is_synthetic": True, "patient_id": patient, "study_id": study,
            "coordinate_system": {}, "source_ct": {}, "limitations": ["x"],
            "structures": [{"id": "stone_001", "type": "stone", "file": "stone_001.glb",
                            "provenance": "bogus" if bad_prov else "threshold_derived", "validated": False,
                            "measurements": {"volume_mm3": 268.0}, "mesh_stats": {}}]}
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        z.writestr("patient_model/metadata.json", json.dumps(meta))
        if with_file:
            z.writestr("patient_model/stone_001.glb", b"glTF-fake")
    return buf.getvalue()


def test_patient_pseudonymisation_and_phi_rejected(client):
    assert client.post("/api/patients", json={"name": "John Doe"}).status_code == 422      # extra field forbidden
    assert client.post("/api/patients", json={"patient_id": "John Doe"}).status_code == 422
    r = client.post("/api/patients", json={"age_years": 54, "sex": "male"})
    assert r.status_code == 201 and r.json()["patient_id"].startswith("ST-P")
    assert client.post("/api/patients", json={"patient_id": r.json()["patient_id"]}).status_code == 409
    assert client.get("/api/patients").status_code == 200
    assert client.get("/api/patients/ST-NOPE").status_code == 404


def test_study_validation_and_path_traversal_ids(client):
    mk_patient_study(client)
    assert client.post("/api/studies", json={"patient_id": "ST-P001", "study_id": "../../etc"}).status_code == 422
    assert client.post("/api/studies", json={"patient_id": "ST-NOPE"}).status_code == 404
    assert client.post("/api/studies", json={"patient_id": "ST-P001", "study_id": "STUDY-001"}).status_code == 409
    assert client.get("/api/studies/STUDY-001").json()["model_status"] == "pending"


def test_process_requires_upload_and_rejects_zipslip(client):
    mk_patient_study(client)
    assert client.post("/api/process", json={"study_id": "STUDY-001"}).status_code == 409
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        z.writestr("../evil.dcm", b"x")
    r = client.post("/api/studies/STUDY-001/upload", files={"file": ("a.zip", buf.getvalue())})
    assert r.status_code == 400
    assert client.post("/api/studies/STUDY-001/upload", files={"file": ("a.zip", b"notazip")}).status_code == 400


def test_model_package_validation_and_download(client):
    mk_patient_study(client)
    ok = client.post("/api/models", data={"study_id": "STUDY-001"}, files={"file": ("m.zip", pkg_zip())})
    assert ok.status_code == 201, ok.text
    mid = ok.json()["model_id"]
    assert ok.json()["is_synthetic"] is True
    assert client.get("/api/studies/STUDY-001").json()["model_status"] == "ready"
    f = client.get(f"/api/models/{mid}/files/stone_001.glb")
    assert f.status_code == 200 and f.content == b"glTF-fake"
    assert client.get(f"/api/models/{mid}/files/secret.txt").status_code == 400
    assert client.get(f"/api/models/by-study/STUDY-001").json()["model_id"] == mid
    # wrong patient / missing file / bad provenance -> 422 and nothing registered
    mk_patient_study(client, "ST-P002", "STUDY-002")
    r = client.post("/api/models", data={"study_id": "STUDY-002"}, files={"file": ("m.zip", pkg_zip())})
    assert r.status_code == 422 and "wrong patient" in json.dumps(r.json())
    assert client.post("/api/models", data={"study_id": "STUDY-001"},
                       files={"file": ("m.zip", pkg_zip(with_file=False))}).status_code == 422
    assert client.post("/api/models", data={"study_id": "STUDY-001"},
                       files={"file": ("m.zip", pkg_zip(bad_prov=True))}).status_code == 422
    assert client.get("/api/models/by-study/STUDY-002").status_code == 404


def test_session_events_report_flow(client):
    mk_patient_study(client)
    client.post("/api/models", data={"study_id": "STUDY-001"}, files={"file": ("m.zip", pkg_zip())})
    s = client.post("/api/sessions", json={"study_id": "STUDY-001", "procedure": "RIRS"})
    assert s.status_code == 201
    sid = s.json()["session_id"]
    assert s.json()["model_id"] is not None
    ev = lambda t, ts, **kw: {"event_type": t, "timestamp": ts, "instrument_id": "I1", "position": [0, 0, 0],
                              "event_parameters": kw}
    batch = [ev("laser_activation", "2026-11-15T10:30:00", configured_energy_j=1.0),
             ev("laser_deactivation", "2026-11-15T10:30:05+00:00", pulse_count=20, delivered_energy_j=19.0),
             ev("collision", "2026-11-15T16:00:06+05:30"),   # = 10:30:06 UTC -> offsets must be honoured
             ev("fragment_generation", "2026-11-15T10:30:07", fragment_id="F1", volume_mm3=50.0)]
    assert client.post(f"/api/sessions/{sid}/events", json=batch).json()["accepted"] == 4
    assert client.post(f"/api/sessions/{sid}/events", json=ev("not_a_type", "2026-11-15T10:31:00")).status_code == 422
    assert client.post(f"/api/sessions/{sid}/events", json={**ev("collision", "2026-11-15T10:31:00"),
                                                           "session_id": "SESSION-OTHER"}).status_code == 422
    assert client.post(f"/api/sessions/{sid}/events", json=ev("collision", "2026-11-15T10:31:00")).status_code == 201
    evs = client.get(f"/api/sessions/{sid}/events").json()
    assert len(evs) == 5 and [e["event_type"] for e in evs][2] == "collision"   # sorted by UTC time
    assert client.post(f"/api/sessions/{sid}/end").json()["status"] == "completed"
    assert client.post(f"/api/sessions/{sid}/events", json=ev("collision", "2026-11-15T10:32:00")).status_code == 409
    rep = client.post("/api/reports", json={"session_id": sid})
    assert rep.status_code == 201
    m = rep.json()["summary"]
    assert m["collision_count"] == 2 and m["laser_pulse_count"] == 20 and m["initial_stone_volume_mm3"] == 268.0
    assert m["residual_fragment_volume_mm3"] == 50.0 and "SYNTHETIC" in m["data_warning"]
    assert client.get(f"/api/reports/{rep.json()['report_id']}").status_code == 200


def test_auth_roles(tmp_path, monkeypatch):
    monkeypatch.setenv("API_KEYS", "svc:service,doc:doctor")
    monkeypatch.delenv("REQUIRE_AUTH", raising=False)
    with _make_client(tmp_path, monkeypatch, db_name="a.db", storage_name="s") as c:
        assert c.get("/api/patients").status_code == 401
        assert c.post("/api/patients", json={}, headers={"X-API-Key": "doc"}).status_code == 403   # doctor can't register
        assert c.post("/api/patients", json={}, headers={"X-API-Key": "svc"}).status_code == 201
        assert c.get("/api/patients", headers={"X-API-Key": "doc"}).status_code == 200
        assert c.get("/api/health").status_code == 200


def test_login_token_flow_and_pdf(tmp_path, monkeypatch):
    monkeypatch.setenv("REQUIRE_AUTH", "1"); monkeypatch.setenv("ADMIN_USERNAME", "root")
    monkeypatch.setenv("ADMIN_PASSWORD", "a-long-admin-password"); monkeypatch.delenv("API_KEYS", raising=False)
    with _make_client(tmp_path, monkeypatch, db_name="u.db", storage_name="s") as c:
        assert c.get("/api/patients").status_code == 401
        assert c.post("/api/auth/login", json={"username": "root", "password": "wrong"}).status_code == 401
        tok = c.post("/api/auth/login", json={"username": "root", "password": "a-long-admin-password"}).json()["access_token"]
        H = {"Authorization": f"Bearer {tok}"}
        assert c.get("/api/auth/me", headers=H).json()["role"] == "admin"
        assert c.post("/api/auth/users", headers=H, json={"username": "dr_a", "password": "short", "role": "doctor"}).status_code == 422
        assert c.post("/api/auth/users", headers=H, json={"username": "dr_a", "password": "doctor-password-1", "role": "doctor"}).status_code == 201
        dtok = c.post("/api/auth/login", json={"username": "dr_a", "password": "doctor-password-1"}).json()["access_token"]
        assert c.get("/api/patients", headers={"Authorization": f"Bearer {dtok}"}).status_code == 200
        assert c.post("/api/patients", json={}, headers={"Authorization": f"Bearer {dtok}"}).status_code == 403
        assert c.post("/api/auth/users", headers={"Authorization": f"Bearer {dtok}"},
                      json={"username": "x_user", "password": "doctor-password-1", "role": "admin"}).status_code == 403
        c.post("/api/patients", json={"patient_id": "ST-P001"}, headers=H)
        c.post("/api/studies", json={"patient_id": "ST-P001", "study_id": "STUDY-001"}, headers=H)
        sid = c.post("/api/sessions", json={"study_id": "STUDY-001"}, headers=H).json()["session_id"]
        rid = c.post("/api/reports", json={"session_id": sid}, headers=H).json()["report_id"]
        pdf = c.get(f"/api/reports/{rid}/pdf", headers=H)
        assert pdf.status_code == 200 and pdf.content[:5] == b"%PDF-"


def test_radiology_report_upload(client):
    mk_patient_study(client)
    r = client.post("/api/studies/STUDY-001/radiology-report", files={"file": ("r.txt", "Left renal calculus 8 mm".encode())})
    assert r.status_code == 200 and "calculus" in r.json()["radiology_report"]
    r = client.post("/api/studies/STUDY-001/radiology-report", files={"file": ("r.pdf", b"%PDF-1.4 fake")})
    assert r.status_code == 200 and r.json()["radiology_report_file"].endswith("radiology.pdf")
    assert client.post("/api/studies/STUDY-001/radiology-report", files={"file": ("x.bin", b"\xff\xfe\x00\x80")}).status_code == 415


def test_model_provenances_types_and_centerlines_collision_download(client):
    mk_patient_study(client)
    meta = {
        "schema_version": "1.0",
        "is_synthetic": True,
        "patient_id": "ST-P001",
        "study_id": "STUDY-001",
        "coordinate_system": {},
        "source_ct": {},
        "limitations": ["test"],
        "centerlines_file": "centerlines.json",
        "structures": [
            {"id": "kidney_left", "type": "kidney", "file": "kidney_left.glb",
             "provenance": "synthetic_ground_truth", "validated": False, "measurements": {}, "mesh_stats": {}},
            {"id": "tumor", "type": "tumor", "file": "tumor.glb",
             "provenance": "expert_annotation", "validated": False, "measurements": {}, "mesh_stats": {}},
            {"id": "cyst", "type": "cyst", "file": "cyst.glb",
             "provenance": "expert_annotation", "validated": False, "measurements": {}, "mesh_stats": {}},
            {"id": "stone_001", "type": "stone", "file": "stone_001.glb",
             "provenance": "synthetic_inserted", "validated": False, "measurements": {"volume_mm3": 120.0}, "mesh_stats": {}},
        ],
    }
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        z.writestr("patient_model/metadata.json", json.dumps(meta))
        z.writestr("patient_model/kidney_left.glb", b"glTF-kleft")
        z.writestr("patient_model/kidney_left_collision.glb", b"glTF-coll")
        z.writestr("patient_model/tumor.glb", b"glTF-tumor")
        z.writestr("patient_model/cyst.glb", b"glTF-cyst")
        z.writestr("patient_model/stone_001.glb", b"glTF-stone")
        z.writestr("patient_model/centerlines.json", b'{"schema_version":"1.0"}')

    res = client.post("/api/models", data={"study_id": "STUDY-001"}, files={"file": ("m.zip", buf.getvalue())})
    assert res.status_code == 201, res.text
    mid = res.json()["model_id"]
    file_names = {f["name"] for f in res.json()["files"]}
    assert {"centerlines.json", "kidney_left_collision.glb", "metadata.json"}.issubset(file_names)

    cl_dl = client.get(f"/api/models/{mid}/files/centerlines.json")
    assert cl_dl.status_code == 200 and cl_dl.content == b'{"schema_version":"1.0"}'
    col_dl = client.get(f"/api/models/{mid}/files/kidney_left_collision.glb")
    assert col_dl.status_code == 200 and col_dl.content == b"glTF-coll"
    meta_dl = client.get(f"/api/models/{mid}/files/metadata.json")
    assert meta_dl.status_code == 200

    # Strict path-traversal and disallowed-file rejections
    assert client.get(f"/api/models/{mid}/files/..%2Fmetadata.json").status_code in (400, 404)
    assert client.get(f"/api/models/{mid}/files/..centerlines.json").status_code == 400
    assert client.get(f"/api/models/{mid}/files/other.json").status_code == 400
