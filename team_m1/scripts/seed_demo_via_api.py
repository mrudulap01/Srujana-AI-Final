r"""Seed the 3 demo patients/studies/model packages via the live team_m1 REST API using X-API-Key.

Usage (while backend is running on http://127.0.0.1:8000):
  .\.venv\Scripts\python.exe scripts\seed_demo_via_api.py
"""
from __future__ import annotations

import argparse
import io
import os
from pathlib import Path
import sys
import zipfile

import requests

ROOT = Path(__file__).resolve().parents[1]
PACKAGES_DIR = ROOT.parent / "model_packages"

DEMO_CASES: list[tuple[str, str, str]] = [
    ("ST-TEST-SYN", "STUDY-SYN-001", "m2_synthetic"),
    ("ST-K064", "STUDY-K064", "kits23_real_nav_v2"),
    ("ST-REAL-001", "STUDY-TS-EXAMPLE", "m2_real_ai_one_case"),
]


def _zip_package(folder: Path) -> bytes:
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED) as zf:
        for p in sorted(folder.iterdir()):
            if p.is_file() and (p.suffix.lower() == ".glb" or p.name in ("metadata.json", "centerlines.json")):
                zf.write(p, f"patient_model/{p.name}")
    return buf.getvalue()


def main() -> int:
    ap = argparse.ArgumentParser(description="Seed demo packages via team_m1 API")
    ap.add_argument("--base-url", default="http://127.0.0.1:8000")
    ap.add_argument("--api-key", default=os.environ.get("SURGITWIN_API_KEY", "svc-key"))
    args = ap.parse_args()

    base = args.base_url.rstrip("/")
    headers = {"X-API-Key": args.api_key}

    try:
        h = requests.get(f"{base}/api/health", timeout=5)
        h.raise_for_status()
    except Exception as exc:
        print(f"ERROR: Backend not reachable at {base}: {exc}", file=sys.stderr)
        return 1

    for patient_id, study_id, folder_name in DEMO_CASES:
        folder = PACKAGES_DIR / folder_name
        if not folder.is_dir():
            print(f"SKIP {study_id}: missing {folder}")
            continue

        # Ensure patient exists (201 created or 409 already exists)
        rp = requests.post(f"{base}/api/patients", json={"patient_id": patient_id}, headers=headers, timeout=10)
        if rp.status_code not in (201, 409):
            raise RuntimeError(f"POST /api/patients failed for {patient_id}: {rp.status_code} {rp.text}")

        # Ensure study exists (201 created or 409 already exists)
        rs = requests.post(f"{base}/api/studies", json={"patient_id": patient_id, "study_id": study_id}, headers=headers, timeout=10)
        if rs.status_code not in (201, 409):
            raise RuntimeError(f"POST /api/studies failed for {study_id}: {rs.status_code} {rs.text}")

        # Skip upload if a ready model already exists for this study
        existing = requests.get(f"{base}/api/models/by-study/{study_id}", headers=headers, timeout=10)
        if existing.status_code == 200:
            print(f"OK   {patient_id} / {study_id} -> already seeded ({existing.json().get('model_id')})")
            continue

        payload = _zip_package(folder)
        rm = requests.post(
            f"{base}/api/models",
            data={"study_id": study_id},
            files={"file": (f"{study_id}.zip", payload)},
            headers=headers,
            timeout=30,
        )
        if rm.status_code != 201:
            raise RuntimeError(f"POST /api/models failed for {study_id}: {rm.status_code} {rm.text}")
        print(f"SEED {patient_id} / {study_id} -> {rm.status_code} {rm.json().get('model_id')} ({folder_name})")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
