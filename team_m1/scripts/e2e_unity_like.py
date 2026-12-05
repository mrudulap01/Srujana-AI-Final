"""Unity-like end-to-end API client using ONLY `requests`.

Simulates Unity connecting to the running SurgiTwin Member 1 FastAPI server:
  1. GET /api/patients (+ patient detail to pick a study)
  2. GET /api/models/by-study/{study_id}
  3. GET /api/models/{model_id}/files/{name} for all model GLB/JSON files
  4. POST /api/sessions
  5. POST /api/sessions/{session_id}/events with a 20-event Contract 4 batch
  6. POST /api/sessions/{session_id}/end
  7. POST /api/reports
  8. GET /api/reports/{report_id}/pdf and assert %PDF header, patient_id, and disclaimers

Usage:
  python scripts/e2e_unity_like.py --base-url http://127.0.0.1:8000 --api-key svc-key
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import re
import sys
import zlib

import requests


def extract_pdf_text(pdf_bytes: bytes) -> str:
    """Extract ASCII/latin-1 text from ReportLab PDF (handles ASCII85Decode + FlateDecode streams)."""
    import base64

    parts = [pdf_bytes.decode("latin-1", errors="ignore")]
    for m in re.finditer(rb"stream\r?\n(.*?)endstream", pdf_bytes, re.S):
        raw = m.group(1).strip()
        if raw.endswith(b"~>"):
            a85_body = raw[:-2]
            if a85_body.startswith(b"<~"):
                a85_body = a85_body[2:]
            try:
                raw = base64.a85decode(a85_body, adobe=False)
            except Exception:
                pass
        try:
            parts.append(zlib.decompress(raw).decode("latin-1", errors="ignore"))
        except Exception:
            parts.append(raw.decode("latin-1", errors="ignore"))
    return "\n".join(parts)


def build_20_events(session_id: str) -> list[dict]:
    """Build a realistic 20-event Contract 4 batch (note: wall contact uses event_type='collision')."""
    t0 = dt.datetime(2026, 12, 5, 12, 0, 0, tzinfo=dt.timezone.utc)

    def ev(sec: float, etype: str, inst: str, pos: list[float], **params) -> dict:
        return {
            "session_id": session_id,
            "event_type": etype,
            "timestamp": (t0 + dt.timedelta(seconds=sec)).isoformat().replace("+00:00", "Z"),
            "instrument_id": inst,
            "position": pos,
            "event_parameters": params,
        }

    return [
        ev(0.0, "instrument_insertion", "scope_01", [0.045, -0.120, -0.030], depth_mm=15.0),
        ev(1.0, "instrument_insertion", "scope_01", [0.045, -0.095, -0.030], depth_mm=40.0),
        ev(2.0, "instrument_insertion", "scope_01", [0.045, -0.070, -0.030], depth_mm=65.0),
        ev(3.0, "collision", "scope_01", [0.046, -0.055, -0.030], contact_kind="wall_contact", structure="ureter_right"),
        ev(4.0, "instrument_insertion", "scope_01", [0.045, -0.040, -0.030], depth_mm=95.0),
        ev(5.0, "collision", "scope_01", [0.045, -0.025, -0.031], contact_kind="wall_contact", structure="ureter_right"),
        ev(6.0, "instrument_insertion", "scope_01", [0.045, -0.008, -0.030], depth_mm=120.0),
        ev(7.0, "instrument_insertion", "scope_01", [0.045, 0.005, -0.030], depth_mm=137.0),
        ev(8.0, "collision", "scope_01", [0.048, 0.008, -0.029], contact_kind="wall_contact", structure="calyx_middle_right"),
        ev(9.0, "instrument_insertion", "scope_01", [0.055, 0.011, -0.028], depth_mm=149.0),
        ev(10.0, "laser_activation", "laser_01", [0.059, 0.012, -0.028],
           configured_energy_j=0.8, frequency_hz=12, pulse_duration_ms=0.5, fibre_diameter_um=272, target_stone_id="stone_001"),
        ev(12.5, "laser_deactivation", "laser_01", [0.059, 0.012, -0.028], pulse_count=30, delivered_energy_j=24.0),
        ev(13.0, "fragment_generation", "laser_01", [0.060, 0.012, -0.028],
           fragment_id="frag_001", volume_mm3=42.5, parent_id="stone_001"),
        ev(13.2, "fragment_generation", "laser_01", [0.060, 0.012, -0.028],
           fragment_id="frag_002", volume_mm3=31.0, parent_id="stone_001"),
        ev(14.0, "collision", "scope_01", [0.059, 0.012, -0.027], contact_kind="wall_contact", structure="calyx_middle_right"),
        ev(15.0, "laser_activation", "laser_01", [0.060, 0.012, -0.028],
           configured_energy_j=0.6, frequency_hz=15, pulse_duration_ms=0.4, fibre_diameter_um=272, target_stone_id="frag_001"),
        ev(17.0, "laser_deactivation", "laser_01", [0.060, 0.012, -0.028], pulse_count=30, delivered_energy_j=18.0),
        ev(17.5, "fragment_generation", "laser_01", [0.060, 0.012, -0.028],
           fragment_id="frag_001a", volume_mm3=18.0, parent_id="frag_001"),
        ev(17.6, "fragment_generation", "laser_01", [0.060, 0.012, -0.028],
           fragment_id="frag_001b", volume_mm3=15.0, parent_id="frag_001"),
        ev(19.0, "collision", "scope_01", [0.056, 0.010, -0.029], contact_kind="wall_contact", structure="calyx_middle_right"),
    ]


def main() -> int:
    ap = argparse.ArgumentParser(description="Unity-like SurgiTwin API client E2E check")
    ap.add_argument("--base-url", default="http://127.0.0.1:8000")
    ap.add_argument("--api-key", default=os.environ.get("SURGITWIN_API_KEY", "svc-key"))
    ap.add_argument("--study-id", default=None, help="Optional study_id; otherwise picks the first patient's first study")
    ap.add_argument("--dump-json", default=None, help="Optional path to save full request/response samples JSON")
    args = ap.parse_args()

    base = args.base_url.rstrip("/")
    headers = {"X-API-Key": args.api_key}
    samples: dict = {}

    # 1. GET /api/patients
    r = requests.get(f"{base}/api/patients", headers=headers, timeout=15)
    r.raise_for_status()
    patients = r.json()
    samples["get_patients"] = patients
    assert patients, "No patients found on server"
    print(f"1. GET /api/patients -> {r.status_code} ({len(patients)} patient(s))")

    # Select patient & study
    patient_id = None
    study_id = args.study_id
    for p in patients:
        pd = requests.get(f"{base}/api/patients/{p['patient_id']}", headers=headers, timeout=15)
        pd.raise_for_status()
        detail = pd.json()
        if study_id:
            if any(s["study_id"] == study_id for s in detail.get("studies", [])):
                patient_id = p["patient_id"]
                samples["get_patient_detail"] = detail
                break
        elif detail.get("studies"):
            for s in detail["studies"]:
                if s.get("model_status") == "ready":
                    patient_id = p["patient_id"]
                    study_id = s["study_id"]
                    samples["get_patient_detail"] = detail
                    break
            if study_id:
                break
    assert patient_id and study_id, "No study with a ready model found"
    print(f"   Selected patient={patient_id}, study={study_id}")

    # 2. GET /api/models/by-study/{study_id}
    r = requests.get(f"{base}/api/models/by-study/{study_id}", headers=headers, timeout=15)
    r.raise_for_status()
    model = r.json()
    samples["get_model_by_study"] = {**model, "metadata": {"schema_version": model["metadata"].get("schema_version"), "is_synthetic": model["metadata"].get("is_synthetic"), "structures_count": len(model["metadata"].get("structures", []))}}
    model_id = model["model_id"]
    print(f"2. GET /api/models/by-study/{study_id} -> {r.status_code} (model_id={model_id}, files={len(model['files'])})")

    # 3. Download all listed model files
    for fentry in model["files"]:
        fr = requests.get(f"{base}{fentry['url']}", headers=headers, timeout=30)
        fr.raise_for_status()
        assert len(fr.content) == fentry["bytes"], f"Size mismatch for {fentry['name']}"
        if fentry["name"].endswith(".glb"):
            assert fr.content[:4] == b"glTF", f"{fentry['name']} missing glTF magic"
        elif fentry["name"].endswith(".json"):
            json.loads(fr.content.decode("utf-8"))
        print(f"3. GET {fentry['url']} -> {fr.status_code} ({len(fr.content)} bytes)")

    # 4. POST /api/sessions
    sess_req = {"study_id": study_id, "procedure": "RIRS", "model_id": model_id}
    r = requests.post(f"{base}/api/sessions", json=sess_req, headers=headers, timeout=15)
    r.raise_for_status()
    session = r.json()
    session_id = session["session_id"]
    samples["post_sessions_req"] = sess_req
    samples["post_sessions_resp"] = session
    print(f"4. POST /api/sessions -> {r.status_code} (session_id={session_id})")

    # 5. POST /api/sessions/{id}/events (batch of 20)
    batch = build_20_events(session_id)
    assert len(batch) == 20
    r = requests.post(f"{base}/api/sessions/{session_id}/events", json=batch, headers=headers, timeout=15)
    r.raise_for_status()
    ev_resp = r.json()
    assert ev_resp["accepted"] == 20
    samples["post_events_req_sample"] = batch[:2]
    samples["post_events_resp"] = ev_resp
    print(f"5. POST /api/sessions/{session_id}/events -> {r.status_code} (accepted={ev_resp['accepted']})")

    # 6. POST /api/sessions/{id}/end
    r = requests.post(f"{base}/api/sessions/{session_id}/end", headers=headers, timeout=15)
    r.raise_for_status()
    ended = r.json()
    assert ended["status"] == "completed" and ended["event_count"] == 20
    samples["post_session_end_resp"] = ended
    print(f"6. POST /api/sessions/{session_id}/end -> {r.status_code} (status={ended['status']}, event_count={ended['event_count']})")

    # 7. POST /api/reports
    rep_req = {"session_id": session_id}
    r = requests.post(f"{base}/api/reports", json=rep_req, headers=headers, timeout=15)
    r.raise_for_status()
    report = r.json()
    report_id = report["report_id"]
    samples["post_reports_req"] = rep_req
    samples["post_reports_resp"] = report
    print(f"7. POST /api/reports -> {r.status_code} (report_id={report_id}, summary_events={report['summary']['event_count']})")

    # 8. GET /api/reports/{report_id}/pdf
    r = requests.get(f"{base}/api/reports/{report_id}/pdf", headers=headers, timeout=15)
    r.raise_for_status()
    pdf_bytes = r.content
    assert pdf_bytes[:4] == b"%PDF", "PDF response did not start with %PDF"
    pdf_text = extract_pdf_text(pdf_bytes)
    assert patient_id in pdf_text, f"patient_id {patient_id} not found in PDF text"
    assert "Not a validated clinical outcome" in pdf_text, "Clinical disclaimer missing from PDF"
    if model["is_synthetic"]:
        assert "SYNTHETIC" in pdf_text, "Synthetic disclaimer missing from PDF"
    print(f"8. GET /api/reports/{report_id}/pdf -> {r.status_code} ({len(pdf_bytes)} bytes, %PDF verified, patient_id + disclaimers verified)")

    if args.dump_json:
        with open(args.dump_json, "w", encoding="utf-8") as f:
            json.dump(samples, f, indent=2)

    print("UNITY-LIKE E2E CHECK: ALL STEPS PASSED")
    return 0


if __name__ == "__main__":
    sys.exit(main())
