"""Pydantic v2 validation schemas for SurgiTwin FastAPI endpoints."""

from __future__ import annotations

from datetime import datetime, timezone
from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator


class PatientCreate(BaseModel):
    """Request body for creating a patient record."""

    external_id: str = Field(..., min_length=1, max_length=64)
    display_name: str = Field(..., min_length=1, max_length=160)
    age: int | None = Field(default=None, ge=0, le=130)
    sex: Literal["M", "F", "O", "U"] | None = Field(default=None)
    clinical_notes: str = Field(default="", max_length=2000)
    is_demo: bool = Field(default=False)

    @field_validator("external_id", "display_name")
    @classmethod
    def _strip_non_empty(cls, v: str) -> str:
        cleaned = v.strip()
        if not cleaned:
            raise ValueError("Field cannot be blank.")
        return cleaned


class PatientOut(BaseModel):
    """Serialized patient record."""

    model_config = ConfigDict(from_attributes=True)

    id: int
    external_id: str
    display_name: str
    age: int | None
    sex: str | None
    clinical_notes: str
    is_demo: bool
    created_at: datetime


class StudyCreate(BaseModel):
    """Request body for registering a CT study (and optional glTF model package)."""

    patient_id: int = Field(..., ge=1)
    study_uid: str = Field(..., min_length=1, max_length=128)
    modality: str = Field(default="CT", min_length=1, max_length=32)
    source_format: Literal["NIfTI", "DICOM"] = Field(default="NIfTI")
    source_path: str = Field(..., min_length=1, max_length=512)
    dimensions_zyx: list[int] = Field(..., min_length=3, max_length=3)
    voxel_spacing_mm: list[float] = Field(..., min_length=3, max_length=3)
    orientation_code: str = Field(default="LPS", min_length=3, max_length=16)
    model_package_dir: str | None = Field(default=None, max_length=512)
    model_name: str | None = Field(default=None, max_length=160)

    @field_validator("dimensions_zyx")
    @classmethod
    def _positive_dims(cls, v: list[int]) -> list[int]:
        if any(d <= 0 for d in v):
            raise ValueError("dimensions_zyx entries must be positive integers.")
        return v

    @field_validator("voxel_spacing_mm")
    @classmethod
    def _positive_spacing(cls, v: list[float]) -> list[float]:
        if any(s <= 0.0 for s in v):
            raise ValueError("voxel_spacing_mm entries must be positive floats.")
        return v


class StudyOut(BaseModel):
    """Serialized study record."""

    model_config = ConfigDict(from_attributes=True)

    id: int
    patient_id: int
    study_uid: str
    modality: str
    source_format: str
    source_path: str
    dimensions_zyx: list[int]
    voxel_spacing_mm: list[float]
    orientation_code: str
    model_id: int | None = None
    created_at: datetime


class ModelFileEntry(BaseModel):
    """Download descriptor for a single file inside a 3D model package."""

    name: str
    filename: str
    download_url: str
    file_size_bytes: int
    synthetic: bool = False
    provenance: str = ""


class ModelOut(BaseModel):
    """Model package response containing metadata.json and static download URLs."""

    id: int
    study_id: int
    patient_id: int
    name: str
    package_dir: str
    coordinate_convention: str
    units: str
    has_synthetic_structures: bool
    synthetic_disclaimer: str | None = None
    files: list[ModelFileEntry]
    metadata_url: str
    metadata: dict[str, Any]
    created_at: datetime


class SessionCreate(BaseModel):
    """Request body to start a 3D review/simulation session."""

    patient_id: int = Field(..., ge=1)
    study_id: int = Field(..., ge=1)
    model_id: int = Field(..., ge=1)
    operator_name: str = Field(default="Clinician/Engineer", min_length=1, max_length=120)
    notes: str = Field(default="", max_length=2000)


class SessionEventCreate(BaseModel):
    """Contract event payload for POST /api/sessions/{id}/events."""

    event_type: Literal[
        "session_start",
        "structure_toggle",
        "opacity_change",
        "camera_move",
        "camera_reset",
        "slice_scroll",
        "measurement",
        "tool_select",
        "clip_plane",
        "snapshot",
        "note",
        "session_end",
    ]
    structure_name: str | None = Field(default=None, max_length=128)
    payload: dict[str, Any] = Field(default_factory=dict)
    timestamp: datetime = Field(default_factory=lambda: datetime.now(timezone.utc))


class SessionEventOut(BaseModel):
    """Serialized session event."""

    model_config = ConfigDict(from_attributes=True)

    id: int
    session_id: int
    event_type: str
    structure_name: str | None
    payload: dict[str, Any]
    timestamp: datetime


class SessionOut(BaseModel):
    """Serialized review/simulation session."""

    model_config = ConfigDict(from_attributes=True)

    id: int
    patient_id: int
    study_id: int
    model_id: int
    operator_name: str
    notes: str
    created_at: datetime
    events: list[SessionEventOut] = Field(default_factory=list)


class ReportCreate(BaseModel):
    """Request body to generate a PDF report for a session."""

    session_id: int = Field(..., ge=1)
    title: str = Field(default="SurgiTwin 3D Anatomical Reconstruction & Session Report", min_length=1, max_length=200)
    include_events: bool = Field(default=True)


class ReportOut(BaseModel):
    """Serialized generated PDF report metadata."""

    model_config = ConfigDict(from_attributes=True)

    id: int
    session_id: int
    patient_id: int
    model_id: int
    title: str
    file_path: str
    download_url: str
    file_size_bytes: int
    synthetic_disclaimer_included: bool
    created_at: datetime
