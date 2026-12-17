"""HTTP client linking SurgiTwin Console (Streamlit) to Member 1's FastAPI backend."""

from __future__ import annotations

from dataclasses import dataclass
import io
from pathlib import Path
import re
from typing import Any
import zipfile

import requests

PATIENT_ID_RE = re.compile(r"^ST-[A-Z0-9][A-Z0-9-]{0,30}$")
STUDY_ID_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")
MAX_RADIOLOGY_REPORT_CHARS = 20000


def extract_pdf_text(pdf_bytes: bytes, max_chars: int = MAX_RADIOLOGY_REPORT_CHARS) -> tuple[str, bool]:
    """Extract plain text from a local PDF byte buffer without storing or uploading the PDF."""
    from pypdf import PdfReader

    reader = PdfReader(io.BytesIO(pdf_bytes))
    pages = [(page.extract_text() or "").strip() for page in reader.pages]
    text = "\n\n".join(p for p in pages if p).strip()
    if len(text) > max_chars:
        return text[:max_chars], True
    return text, False


def validate_patient_id(patient_id: str) -> tuple[bool, str]:
    """Validate pseudonymised patient_id against team_m1 backend regex."""
    val = (patient_id or "").strip()
    if not PATIENT_ID_RE.match(val):
        return False, "patient_id must match ^ST-[A-Z0-9][A-Z0-9-]{0,30}$ (e.g. ST-K064)."
    return True, ""


def validate_study_id(study_id: str) -> tuple[bool, str]:
    """Validate study_id against team_m1 backend regex."""
    val = (study_id or "").strip()
    if not STUDY_ID_RE.match(val):
        return False, "study_id must match ^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$ (e.g. STUDY-K064)."
    return True, ""


def zip_package_directory(pkg_dir: str | Path) -> bytes:
    """Create an in-memory ZIP archive with ``patient_model/<file>`` entries."""
    root = Path(pkg_dir)
    if not root.is_dir():
        raise FileNotFoundError(f"Package directory not found: {root}")
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for item in sorted(root.iterdir()):
            if item.is_file() and (item.suffix.lower() == ".glb" or item.name in ("metadata.json", "centerlines.json")):
                zf.write(item, f"patient_model/{item.name}")
    return buf.getvalue()


@dataclass
class LinkResponse:
    """Structured non-throwing response from BackendLink calls."""

    ok: bool
    status_code: int = 0
    data: Any = None
    error: str = ""


class BackendLink:
    """Requests-based client for Member 1's FastAPI backend (never logs or stores API keys)."""

    def __init__(
        self,
        base_url: str = "http://127.0.0.1:8000",
        api_key: str = "svc-key",
        timeout_s: float = 10.0,
    ) -> None:
        self.base_url = (base_url or "http://127.0.0.1:8000").strip().rstrip("/")
        self.api_key = (api_key or "").strip()
        self.timeout_s = float(timeout_s)

    def _headers(self) -> dict[str, str]:
        return {"X-API-Key": self.api_key} if self.api_key else {}

    def _url(self, path: str) -> str:
        clean = path if path.startswith("/") else f"/{path}"
        return f"{self.base_url}{clean}"

    @staticmethod
    def _error_detail(resp: requests.Response) -> str:
        try:
            payload = resp.json()
            if isinstance(payload, dict) and "detail" in payload:
                return f"HTTP {resp.status_code}: {payload['detail']}"
        except Exception:
            pass
        txt = (resp.text or "").strip()
        return f"HTTP {resp.status_code}: {txt[:300]}" if txt else f"HTTP {resp.status_code}"

    def _request(self, method: str, path: str, **kwargs: Any) -> LinkResponse:
        kwargs.setdefault("timeout", self.timeout_s)
        headers = dict(kwargs.pop("headers", {}) or {})
        headers.update(self._headers())
        try:
            resp = requests.request(method, self._url(path), headers=headers, **kwargs)
        except requests.exceptions.Timeout:
            return LinkResponse(ok=False, error=f"Request timed out after {self.timeout_s:.0f}s.")
        except requests.exceptions.ConnectionError:
            return LinkResponse(ok=False, error=f"Backend unreachable at {self.base_url}.")
        except requests.exceptions.RequestException as exc:
            return LinkResponse(ok=False, error=f"Network error: {type(exc).__name__}")

        if 200 <= resp.status_code < 300:
            ctype = resp.headers.get("content-type", "")
            if "application/json" in ctype or path.startswith("/api/"):
                if "application/pdf" in ctype or "/files/" in path or path.endswith("/pdf"):
                    return LinkResponse(ok=True, status_code=resp.status_code, data=resp.content)
                try:
                    return LinkResponse(ok=True, status_code=resp.status_code, data=resp.json())
                except ValueError:
                    return LinkResponse(ok=True, status_code=resp.status_code, data=resp.content)
            return LinkResponse(ok=True, status_code=resp.status_code, data=resp.content)

        return LinkResponse(ok=False, status_code=resp.status_code, error=self._error_detail(resp))

    def health(self) -> LinkResponse:
        """Check GET /api/health."""
        return self._request("GET", "/api/health")

    def list_patients(self) -> LinkResponse:
        """Fetch patients (GET /api/patients) and each patient's studies (GET /api/patients/{id})."""
        res = self._request("GET", "/api/patients")
        if not res.ok:
            return res
        patients = res.data or []
        detailed: list[dict[str, Any]] = []
        for p in patients:
            pid = p.get("patient_id")
            if not pid:
                continue
            det = self._request("GET", f"/api/patients/{pid}")
            if det.ok and isinstance(det.data, dict):
                detailed.append(det.data)
            else:
                detailed.append({**p, "studies": []})
        return LinkResponse(ok=True, status_code=200, data=detailed)

    def ensure_patient_and_study(
        self,
        patient_id: str,
        study_id: str,
        age_years: int | None = None,
        sex: str | None = None,
        scan_date: str | None = None,
        radiology_report: str | None = None,
    ) -> LinkResponse:
        """Validate IDs locally, then ensure patient and study exist on the backend."""
        ok_p, msg_p = validate_patient_id(patient_id)
        if not ok_p:
            return LinkResponse(ok=False, status_code=422, error=msg_p)
        ok_s, msg_s = validate_study_id(study_id)
        if not ok_s:
            return LinkResponse(ok=False, status_code=422, error=msg_s)

        pid = patient_id.strip()
        sid = study_id.strip()
        clean_report = (radiology_report or "").strip()
        if len(clean_report) > MAX_RADIOLOGY_REPORT_CHARS:
            return LinkResponse(
                ok=False,
                status_code=422,
                error=f"radiology_report exceeds {MAX_RADIOLOGY_REPORT_CHARS} characters.",
            )

        existing_p = self._request("GET", f"/api/patients/{pid}")
        if not existing_p.ok:
            if existing_p.status_code not in (404,):
                return existing_p
            p_body: dict[str, Any] = {"patient_id": pid}
            if age_years is not None:
                p_body["age_years"] = int(age_years)
            if sex is not None:
                p_body["sex"] = sex
            p_res = self._request("POST", "/api/patients", json=p_body)
            if not p_res.ok and p_res.status_code != 409:
                return p_res

        existing_s = self._request("GET", f"/api/studies/{sid}")
        if existing_s.ok and isinstance(existing_s.data, dict):
            owner = existing_s.data.get("patient_id")
            if owner != pid:
                return LinkResponse(
                    ok=False,
                    status_code=409,
                    error=f"Study '{sid}' already belongs to patient '{owner}', not '{pid}'.",
                )
            if clean_report and existing_s.data.get("radiology_report") != clean_report:
                txt_res = self._request(
                    "POST",
                    f"/api/studies/{sid}/radiology-report",
                    files={"file": ("radiology_report.txt", clean_report.encode("utf-8"), "text/plain")},
                )
                if not txt_res.ok:
                    return txt_res
                return LinkResponse(ok=True, status_code=200, data=txt_res.data)
            return LinkResponse(ok=True, status_code=200, data=existing_s.data)

        if not existing_s.ok and existing_s.status_code != 404:
            return existing_s

        s_body: dict[str, Any] = {"patient_id": pid, "study_id": sid}
        if scan_date:
            s_body["scan_date"] = scan_date
        if clean_report:
            s_body["radiology_report"] = clean_report
        s_res = self._request("POST", "/api/studies", json=s_body)
        if not s_res.ok:
            return s_res
        return LinkResponse(ok=True, status_code=s_res.status_code, data=s_res.data)

    def upload_model_zip(self, study_id: str, zip_source: str | Path | bytes) -> LinkResponse:
        """Upload a patient_model.zip via POST /api/models."""
        ok_s, msg_s = validate_study_id(study_id)
        if not ok_s:
            return LinkResponse(ok=False, status_code=422, error=msg_s)
        if isinstance(zip_source, (str, Path)):
            zip_bytes = Path(zip_source).read_bytes()
            filename = Path(zip_source).name
        else:
            zip_bytes = bytes(zip_source)
            filename = "patient_model.zip"

        return self._request(
            "POST",
            "/api/models",
            data={"study_id": study_id.strip()},
            files={"file": (filename, zip_bytes, "application/zip")},
        )

    def get_model(self, study_id: str) -> LinkResponse:
        """Fetch latest model package metadata for a study via GET /api/models/by-study/{study_id}."""
        ok_s, msg_s = validate_study_id(study_id)
        if not ok_s:
            return LinkResponse(ok=False, status_code=422, error=msg_s)
        return self._request("GET", f"/api/models/by-study/{study_id.strip()}")

    def download_model_file(self, model_id: str, filename: str) -> LinkResponse:
        """Download a single model file via GET /api/models/{model_id}/files/{filename}."""
        return self._request("GET", f"/api/models/{model_id}/files/{filename}")

    def get_session_report_pdf(self, session_id: str) -> LinkResponse:
        """Generate report (POST /api/reports) and fetch PDF bytes (GET /api/reports/{id}/pdf)."""
        sid = (session_id or "").strip()
        if not sid:
            return LinkResponse(ok=False, status_code=422, error="session_id is required.")

        rep_res = self._request("POST", "/api/reports", json={"session_id": sid})
        if not rep_res.ok or not isinstance(rep_res.data, dict):
            return rep_res

        report_id = rep_res.data.get("report_id")
        if not report_id:
            return LinkResponse(ok=False, status_code=500, error="Report response missing report_id.")

        pdf_res = self._request("GET", f"/api/reports/{report_id}/pdf")
        if not pdf_res.ok:
            return pdf_res

        return LinkResponse(
            ok=True,
            status_code=200,
            data={"report": rep_res.data, "pdf_bytes": pdf_res.data},
        )

    def create_patient(self, payload: dict[str, Any]) -> LinkResponse:
        """Create a pseudonymised patient + optional intake profile (POST /api/patients)."""
        return self._request("POST", "/api/patients", json=payload)

    def update_patient_profile(self, patient_id: str, payload: dict[str, Any]) -> LinkResponse:
        """Update pseudonymised clinical profile fields (PUT /api/patients/{id}/profile)."""
        return self._request("PUT", f"/api/patients/{patient_id.strip()}/profile", json=payload)

    def list_sessions(self, patient_id: str | None = None, study_id: str | None = None) -> LinkResponse:
        """Fetch simulation sessions from GET /api/sessions."""
        params: dict[str, str] = {}
        if patient_id:
            params["patient_id"] = patient_id.strip()
        if study_id:
            params["study_id"] = study_id.strip()
        return self._request("GET", "/api/sessions", params=params or None)

    def get_session_events(self, session_id: str) -> LinkResponse:
        """Fetch recorded telemetry events for a session (GET /api/sessions/{id}/events)."""
        return self._request("GET", f"/api/sessions/{session_id.strip()}/events")

    def list_reports(self, session_id: str | None = None, patient_id: str | None = None) -> LinkResponse:
        """Fetch generated simulation reports (GET /api/reports)."""
        params: dict[str, str] = {}
        if session_id:
            params["session_id"] = session_id.strip()
        if patient_id:
            params["patient_id"] = patient_id.strip()
        return self._request("GET", "/api/reports", params=params or None)

    def create_report(self, session_id: str) -> LinkResponse:
        """Generate a report for a session (POST /api/reports)."""
        return self._request("POST", "/api/reports", json={"session_id": session_id.strip()})

    def download_report_pdf(self, report_id: str) -> LinkResponse:
        """Download existing PDF bytes for a report (GET /api/reports/{id}/pdf)."""
        return self._request("GET", f"/api/reports/{report_id.strip()}/pdf")

    def delete_patient(self, patient_id: str) -> LinkResponse:
        """Cascade-delete a patient and all associated studies, models, sessions, and reports."""
        return self._request("DELETE", f"/api/patients/{patient_id.strip()}")
