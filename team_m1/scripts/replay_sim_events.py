r"""Replay a realistic Contract-4 simulation event sequence against a live temporary team_m1 backend
with REQUIRE_AUTH=1 and print every computed report metric + verify PDF generation.

Run from team_m1/:
  .\.venv\Scripts\python.exe scripts\replay_sim_events.py
"""
from __future__ import annotations

import datetime as dt
import io
import json
import os
import socket
import subprocess
import sys
import tempfile
import time
import zipfile
from pathlib import Path

import requests

TEAM_M1_DIR = Path(__file__).resolve().parents[1]


def _free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


def _make_package_zip(patient_id: str, study_id: str, initial_stone_mm3: float) -> bytes:
    meta = {
        "schema_version": "1.0",
        "is_synthetic": True,
        "patient_id": patient_id,
        "study_id": study_id,
        "coordinate_system": {"units": "metres"},
        "source_ct": {"volume_file": "ct_volume.nii.gz"},
        "limitations": ["Synthetic replay test package - not a patient scan."],
        "structures": [
            {
                "id": "stone_001",
                "type": "stone",
                "side": "right",
                "file": "stone_001.glb",
                "provenance": "synthetic_ground_truth",
                "validated": False,
                "measurements": {"volume_mm3": initial_stone_mm3, "max_diameter_mm": 8.0},
                "mesh_stats": {"vertices": 8, "faces": 12},
            }
        ],
    }
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("patient_model/metadata.json", json.dumps(meta))
        zf.writestr("patient_model/stone_001.glb", b"glTF-replay-placeholder")
    return buf.getvalue()


def main() -> int:
    port = _free_port()
    base = f"http://127.0.0.1:{port}"
    headers = {"X-API-Key": "svc-key"}

    with tempfile.TemporaryDirectory(prefix="st_replay_", ignore_cleanup_errors=True) as tmp:
        tmp_path = Path(tmp)
        db_path = tmp_path / "replay.db"
        storage_dir = tmp_path / "studies"
        storage_dir.mkdir(parents=True, exist_ok=True)

        env = os.environ.copy()
        env["DATABASE_URL"] = f"sqlite:///{db_path.as_posix()}"
        env["STORAGE_ROOT"] = str(storage_dir)
        env["REQUIRE_AUTH"] = "1"
        env["API_KEYS"] = "svc-key:service,doc-key:doctor"
        env["JWT_SECRET"] = "replay-test-secret"

        proc = subprocess.Popen(
            [sys.executable, "-m", "uvicorn", "backend.app.main:app", "--host", "127.0.0.1", "--port", str(port)],
            cwd=str(TEAM_M1_DIR),
            env=env,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
        )
        try:
            deadline = time.monotonic() + 20.0
            while time.monotonic() < deadline:
                if proc.poll() is not None:
                    raise RuntimeError(f"uvicorn exited prematurely ({proc.returncode}): {proc.stdout.read()}")
                try:
                    if requests.get(f"{base}/api/health", timeout=0.5).status_code == 200:
                        break
                except requests.RequestException:
                    pass
                time.sleep(0.2)
            else:
                raise RuntimeError("Timed out waiting for temporary uvicorn server")

            pid, sid = "ST-REPLAY1", "STUDY-REPLAY-1"
            assert requests.post(f"{base}/api/patients", json={"patient_id": pid}, headers=headers, timeout=10).status_code == 201
            assert requests.post(f"{base}/api/studies", json={"patient_id": pid, "study_id": sid}, headers=headers, timeout=10).status_code == 201

            zip_bytes = _make_package_zip(pid, sid, initial_stone_mm3=268.0)
            up = requests.post(f"{base}/api/models", data={"study_id": sid}, files={"file": ("pkg.zip", zip_bytes)}, headers=headers, timeout=10)
            assert up.status_code == 201, up.text
            model_id = up.json()["model_id"]

            sess = requests.post(f"{base}/api/sessions", json={"study_id": sid, "procedure": "RIRS", "model_id": model_id}, headers=headers, timeout=10)
            assert sess.status_code == 201, sess.text
            session_id = sess.json()["session_id"]

            t0 = dt.datetime(2026, 12, 6, 14, 0, 0, tzinfo=dt.timezone.utc)

            def ev(sec: float, etype: str, inst: str, pos: list[float], **params) -> dict:
                return {
                    "session_id": session_id,
                    "event_type": etype,
                    "timestamp": (t0 + dt.timedelta(seconds=sec)).isoformat().replace("+00:00", "Z"),
                    "instrument_id": inst,
                    "position": pos,
                    "event_parameters": params,
                }

            events = [
                ev(0.0, "instrument_insertion", "ureteroscope_01", [0.045, -0.100, -0.030], depth_mm=15.0),
                ev(1.0, "instrument_insertion", "ureteroscope_01", [0.045, -0.070, -0.030], depth_mm=45.0),
                ev(2.0, "collision", "ureteroscope_01", [0.046, -0.055, -0.030], collider_name="Lumen_Ureter", path="main", depth_mm=60.0),
                ev(3.0, "instrument_insertion", "ureteroscope_01", [0.048, -0.020, -0.030], depth_mm=95.0),
                ev(4.0, "collision", "ureteroscope_01", [0.049, -0.010, -0.029], collider_name="Lumen_Hub", path="main", depth_mm=105.0),
                ev(5.0, "tip_articulation", "ureteroscope_01", [0.052, 0.002, -0.028], articulation_deg=35.0, path="Upper"),
                ev(6.0, "instrument_insertion", "ureteroscope_01", [0.058, 0.010, -0.028], depth_mm=130.0),
                ev(7.0, "collision", "ureteroscope_01", [0.059, 0.011, -0.028], collider_name="stone_001", path="Upper", depth_mm=132.0),
                # Laser activation 1
                ev(8.0, "laser_activation", "laser_01", [0.059, 0.012, -0.028],
                   configured_energy_j=0.8, frequency_hz=12.0, pulse_duration_ms=0.5, fibre_diameter_um=272.0, target_stone_id="stone_001"),
                ev(10.5, "laser_deactivation", "laser_01", [0.059, 0.012, -0.028], pulse_count=30, delivered_energy_j=24.0),
                # Split 1 -> 3 fragments
                ev(10.6, "fragment_generation", "laser_01", [0.059, 0.012, -0.028], fragment_id="stone_001_frag001", volume_mm3=95.0, parent_id="stone_001"),
                ev(10.6, "fragment_generation", "laser_01", [0.060, 0.012, -0.028], fragment_id="stone_001_frag002", volume_mm3=80.0, parent_id="stone_001"),
                ev(10.6, "fragment_generation", "laser_01", [0.058, 0.013, -0.028], fragment_id="stone_001_frag003", volume_mm3=75.0, parent_id="stone_001"),
                # Laser activation 2 on frag001 -> 2 sub-fragments
                ev(12.0, "laser_activation", "laser_01", [0.059, 0.012, -0.028],
                   configured_energy_j=0.6, frequency_hz=15.0, pulse_duration_ms=0.4, fibre_diameter_um=272.0, target_stone_id="stone_001_frag001"),
                ev(14.0, "laser_deactivation", "laser_01", [0.059, 0.012, -0.028], pulse_count=30, delivered_energy_j=18.0),
                ev(14.1, "fragment_generation", "laser_01", [0.059, 0.012, -0.028], fragment_id="stone_001_frag004", volume_mm3=45.0, parent_id="stone_001_frag001"),
                ev(14.1, "fragment_generation", "laser_01", [0.060, 0.012, -0.027], fragment_id="stone_001_frag005", volume_mm3=42.0, parent_id="stone_001_frag001"),
                # Basket retrieval x2
                ev(15.0, "basket_opening", "basket_01", [0.059, 0.012, -0.028], openness=0.8, extension_mm=8.0),
                ev(15.5, "fragment_capture", "basket_01", [0.059, 0.012, -0.028], fragment_id="stone_001_frag004", volume_mm3=45.0),
                ev(16.0, "basket_closing", "basket_01", [0.059, 0.012, -0.028], openness=0.2, held_count=1),
                ev(17.5, "instrument_withdrawal", "ureteroscope_01", [0.045, -0.100, -0.030], depth_mm=5.0),
                ev(18.0, "fragment_retrieval", "basket_01", [0.045, -0.100, -0.030], fragment_id="stone_001_frag004", volume_mm3=45.0),
                ev(19.0, "basket_opening", "basket_01", [0.060, 0.012, -0.027], openness=0.8, extension_mm=8.0),
                ev(19.5, "fragment_capture", "basket_01", [0.060, 0.012, -0.027], fragment_id="stone_001_frag005", volume_mm3=42.0),
                ev(20.0, "basket_closing", "basket_01", [0.060, 0.012, -0.027], openness=0.2, held_count=1),
                ev(21.5, "instrument_withdrawal", "ureteroscope_01", [0.045, -0.100, -0.030], depth_mm=5.0),
                ev(22.0, "fragment_retrieval", "basket_01", [0.045, -0.100, -0.030], fragment_id="stone_001_frag005", volume_mm3=42.0),
            ]

            ev_r = requests.post(f"{base}/api/sessions/{session_id}/events", json=events, headers=headers, timeout=10)
            assert ev_r.status_code == 201, ev_r.text
            assert ev_r.json()["accepted"] == len(events)

            end_r = requests.post(f"{base}/api/sessions/{session_id}/end", headers=headers, timeout=10)
            assert end_r.status_code == 200, end_r.text

            rep_r = requests.post(f"{base}/api/reports", json={"session_id": session_id}, headers=headers, timeout=10)
            assert rep_r.status_code == 201, rep_r.text
            report = rep_r.json()
            summary = report["summary"]
            print("=== REPLAY REPORT METRICS ===")
            print(json.dumps(summary, indent=2))

            pdf_r = requests.get(f"{base}/api/reports/{report['report_id']}/pdf", headers=headers, timeout=10)
            assert pdf_r.status_code == 200 and pdf_r.content.startswith(b"%PDF"), "PDF generation failed"
            print(f"PDF verified: {len(pdf_r.content)} bytes")

            for key in (
                "event_count",
                "collision_count",
                "instrument_path_length_mm",
                "laser_activation_count",
                "laser_active_duration_s",
                "laser_pulse_count",
                "laser_delivered_energy_j",
                "fragment_count_generated",
                "fragments_retrieved",
                "retrieved_volume_mm3",
                "residual_fragment_count",
                "residual_fragment_volume_mm3",
                "initial_stone_volume_mm3",
            ):
                val = summary.get(key)
                assert val is not None and val > 0, f"Expected non-zero metric '{key}', got {val!r}"
            print("REPLAY CHECK: ALL METRICS NON-ZERO & PDF PASSED")
            return 0
        finally:
            proc.terminate()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()


if __name__ == "__main__":
    raise SystemExit(main())
