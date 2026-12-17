import datetime as dt
import re
from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator

from .metrics import EVENT_TYPES

PSEUDO_RE = re.compile(r"^ST-[A-Z0-9][A-Z0-9-]{0,30}$")
ID_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")


class Strict(BaseModel):
    model_config = ConfigDict(extra="forbid")   # a client sending e.g. "name" or "dob" gets a 422, not silent storage


class PatientProfileData(Strict):
    display_name: str | None = Field(default=None, max_length=128)
    disease: str | None = Field(default=None, max_length=128)
    affected_side: Literal["Right", "Left", "right", "left"] | None = None
    stone_size_mm: float | None = Field(default=None, ge=0.0, le=100.0)
    stone_location: str | None = Field(default=None, max_length=64)
    density_hu: float | None = Field(default=None, ge=-1024.0, le=4000.0)
    hydronephrosis: str | None = Field(default=None, max_length=32)
    symptoms: str | None = Field(default=None, max_length=128)
    referring_physician: str | None = Field(default=None, max_length=128)
    allergies: str | None = Field(default=None, max_length=255)
    clinical_notes: str | None = Field(default=None, max_length=2000)
    study_description: str | None = Field(default=None, max_length=255)
    attached_files: list[str] | None = None


class PatientCreate(Strict):
    patient_id: str | None = Field(default=None, description="Pseudonymised id, e.g. ST-P001. Server generates if omitted.")
    age_years: int | None = Field(default=None, ge=0, le=120)
    sex: Literal["male", "female", "other", "unknown"] | None = None
    display_name: str | None = Field(default=None, max_length=128)
    disease: str | None = Field(default=None, max_length=128)
    affected_side: Literal["Right", "Left", "right", "left"] | None = None
    stone_size_mm: float | None = Field(default=None, ge=0.0, le=100.0)
    stone_location: str | None = Field(default=None, max_length=64)
    density_hu: float | None = Field(default=None, ge=-1024.0, le=4000.0)
    hydronephrosis: str | None = Field(default=None, max_length=32)
    symptoms: str | None = Field(default=None, max_length=128)
    referring_physician: str | None = Field(default=None, max_length=128)
    allergies: str | None = Field(default=None, max_length=255)
    clinical_notes: str | None = Field(default=None, max_length=2000)
    study_description: str | None = Field(default=None, max_length=255)

    @field_validator("patient_id")
    @classmethod
    def _pseudo(cls, v):
        if v is not None and not PSEUDO_RE.match(v):
            raise ValueError("patient_id must be a pseudonym like 'ST-P001' (no real identifiers)")
        return v


class PatientOut(BaseModel):
    model_config = ConfigDict(from_attributes=True)
    patient_id: str
    age_years: int | None
    sex: str | None
    created_utc: dt.datetime
    profile: dict[str, Any] | None = None


class StudyCreate(Strict):
    patient_id: str
    study_id: str | None = None
    scan_date: dt.date | None = None
    radiology_report: str | None = Field(default=None, max_length=20000)

    @field_validator("study_id")
    @classmethod
    def _sid(cls, v):
        if v is not None and not ID_RE.match(v):
            raise ValueError("study_id: letters, digits, '_' or '-' only")
        return v


class StudyOut(BaseModel):
    model_config = ConfigDict(from_attributes=True)
    study_id: str
    patient_id: str
    scan_date: dt.date | None
    status: str
    model_status: str
    ct_file_reference: str
    series_uid: str | None
    contrast_phase: str | None
    status_message: str | None
    radiology_report: str | None
    radiology_report_file: str | None = None
    created_utc: dt.datetime


class PatientDetail(PatientOut):
    studies: list[StudyOut] = []


class ProcessRequest(Strict):
    study_id: str
    series_uid: str | None = None
    isotropic_mm: float | None = Field(default=None, gt=0, lt=10)
    make_denoised: bool = False
    auto_model: bool = True                     # after CT processing, also build the 3D model
    kidney_scale: float = Field(default=1.0, ge=0.2, le=5.0)   # 1.0 = true patient size


class JobOut(BaseModel):
    job_id: str
    study_id: str
    status: str
    error_code: str | None = None
    message: str | None = None
    created_utc: dt.datetime
    finished_utc: dt.datetime | None = None
    result: dict | None = None


class ModelFile(BaseModel):
    name: str
    bytes: int
    url: str


class ModelOut(BaseModel):
    model_id: str
    study_id: str
    patient_id: str
    is_synthetic: bool
    files: list[ModelFile]
    metadata: dict[str, Any]
    created_utc: dt.datetime


class SessionCreate(Strict):
    study_id: str
    procedure: Literal["RIRS", "PCNL", "ESWL"] = "RIRS"
    model_id: str | None = None


class SessionOut(BaseModel):
    session_id: str
    study_id: str
    patient_id: str | None = None
    model_id: str | None
    procedure: str
    status: str
    started_utc: dt.datetime
    ended_utc: dt.datetime | None
    event_count: int = 0


class EventIn(Strict):
    """Contract 4 (Member 4 -> Member 1). Positions: Unity world metres."""
    session_id: str | None = None
    event_type: str
    timestamp: dt.datetime
    instrument_id: str | None = Field(default=None, max_length=64)
    position: list[float] | None = None
    event_parameters: dict[str, Any] = Field(default_factory=dict)

    @field_validator("event_type")
    @classmethod
    def _known(cls, v):
        if v not in EVENT_TYPES:
            raise ValueError(f"unknown event_type {v!r}; allowed: {', '.join(EVENT_TYPES)}")
        return v

    @field_validator("position")
    @classmethod
    def _pos(cls, v):
        if v is not None and (len(v) != 3 or any(x != x or abs(x) == float("inf") for x in v)):
            raise ValueError("position must be [x, y, z] finite numbers")
        return v

    @field_validator("timestamp")
    @classmethod
    def _tz(cls, v):
        # Normalise to UTC: SQLite drops offsets, so a '+05:30' stamp would otherwise be stored 5.5 h off.
        return (v if v.tzinfo else v.replace(tzinfo=dt.timezone.utc)).astimezone(dt.timezone.utc)  # naive = UTC


class EventOut(BaseModel):
    seq: int
    event_type: str
    timestamp: dt.datetime
    instrument_id: str | None
    position: list[float] | None
    event_parameters: dict[str, Any]


class ReportCreate(Strict):
    session_id: str


class ReportOut(BaseModel):
    report_id: str
    session_id: str
    study_id: str
    patient_id: str
    procedure: str
    created_utc: dt.datetime
    summary: dict[str, Any]
