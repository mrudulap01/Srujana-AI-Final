"""Tests for patient clinical intake profile and session/report listing endpoints."""
import pathlib
import sys

_HERE = pathlib.Path(__file__).resolve().parent
if str(_HERE) not in sys.path:
    sys.path.insert(0, str(_HERE))

from test_api import client, mk_patient_study  # noqa: E402, F401


def test_patient_profile_registration_and_update(client):
    r = client.post(
        "/api/patients",
        json={
            "patient_id": "ST-UI01",
            "age_years": 52,
            "sex": "female",
            "affected_side": "Left",
            "stone_size_mm": 8.5,
            "stone_location": "Upper calyx",
            "density_hu": 1150,
            "hydronephrosis": "Mild",
            "symptoms": "Flank pain",
            "referring_physician": "Urology Team A",
            "allergies": "None",
            "clinical_notes": "Non-contrast CT",
        },
    )
    assert r.status_code == 201, r.text
    body = r.json()
    assert body["patient_id"] == "ST-UI01"
    assert body["profile"]["affected_side"] == "Left"
    assert body["profile"]["stone_size_mm"] == 8.5
    assert body["profile"]["stone_location"] == "Upper calyx"

    # PHI still rejected strictly
    assert client.post("/api/patients", json={"patient_id": "ST-UI02", "name": "Jane Doe"}).status_code == 422

    # Update profile + attach file list
    u = client.put(
        "/api/patients/ST-UI01/profile",
        json={"hydronephrosis": "Moderate", "attached_files": ["imaging.nii.gz"]},
    )
    assert u.status_code == 200, u.text
    assert u.json()["profile"]["hydronephrosis"] == "Moderate"
    assert u.json()["profile"]["attached_files"] == ["imaging.nii.gz"]


def test_list_sessions_and_reports_endpoints(client):
    mk_patient_study(client, "ST-P100", "STUDY-100")
    s = client.post("/api/sessions", json={"study_id": "STUDY-100", "procedure": "RIRS"})
    assert s.status_code == 201
    sid = s.json()["session_id"]

    client.post(
        f"/api/sessions/{sid}/events",
        json={"event_type": "collision", "timestamp": "2026-12-17T10:00:00Z", "position": [0, 0, 0], "event_parameters": {}},
    )
    client.post(f"/api/sessions/{sid}/end")
    rep = client.post("/api/reports", json={"session_id": sid})
    assert rep.status_code == 201
    rid = rep.json()["report_id"]

    sessions = client.get("/api/sessions?patient_id=ST-P100")
    assert sessions.status_code == 200
    assert any(row["session_id"] == sid and row["patient_id"] == "ST-P100" for row in sessions.json())

    reports = client.get("/api/reports?patient_id=ST-P100")
    assert reports.status_code == 200
    assert any(row["report_id"] == rid and row["session_id"] == sid for row in reports.json())


def test_patient_display_name_disease_and_cascade_delete(client):
    r = client.post(
        "/api/patients",
        json={
            "patient_id": "ST-DEL1",
            "age_years": 38,
            "sex": "female",
            "display_name": "Patient Alpha",
            "disease": "Nephrolithiasis",
        },
    )
    assert r.status_code == 201, r.text
    assert r.json()["profile"]["display_name"] == "Patient Alpha"
    assert r.json()["profile"]["disease"] == "Nephrolithiasis"

    st = client.post("/api/studies", json={"patient_id": "ST-DEL1", "study_id": "STUDY-DEL1"})
    assert st.status_code == 201
    ses = client.post("/api/sessions", json={"study_id": "STUDY-DEL1", "procedure": "RIRS"})
    assert ses.status_code == 201
    sid = ses.json()["session_id"]
    client.post(f"/api/sessions/{sid}/end")
    rep = client.post("/api/reports", json={"session_id": sid})
    assert rep.status_code == 201
    rid = rep.json()["report_id"]

    d = client.delete("/api/patients/ST-DEL1")
    assert d.status_code == 200, d.text
    assert d.json()["deleted"] is True
    assert d.json()["sessions_removed"] == 1
    assert d.json()["reports_removed"] == 1

    assert client.get("/api/patients/ST-DEL1").status_code == 404
    assert client.get("/api/studies/STUDY-DEL1").status_code == 404
    assert client.get(f"/api/reports/{rid}").status_code == 404
