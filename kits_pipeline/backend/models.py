"""SQLAlchemy ORM models for patients, studies, 3D model packages, sessions, events, and reports."""

from __future__ import annotations

from datetime import datetime, timezone
from typing import Any

from sqlalchemy import JSON, Boolean, DateTime, ForeignKey, Integer, String, Text
from sqlalchemy.orm import Mapped, mapped_column, relationship

from backend.database import Base


def _utcnow() -> datetime:
    """Return timezone-aware UTC timestamp."""
    return datetime.now(timezone.utc)


class Patient(Base):
    """Patient record (de-identified or demo)."""

    __tablename__ = "patients"

    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    external_id: Mapped[str] = mapped_column(String(64), unique=True, nullable=False, index=True)
    display_name: Mapped[str] = mapped_column(String(160), nullable=False)
    age: Mapped[int | None] = mapped_column(Integer, nullable=True)
    sex: Mapped[str | None] = mapped_column(String(16), nullable=True)
    clinical_notes: Mapped[str] = mapped_column(Text, default="", nullable=False)
    is_demo: Mapped[bool] = mapped_column(Boolean, default=False, nullable=False)
    created_at: Mapped[datetime] = mapped_column(DateTime(timezone=True), default=_utcnow, nullable=False)

    studies: Mapped[list[Study]] = relationship(back_populates="patient", cascade="all, delete-orphan")


class Study(Base):
    """CT imaging study linked to a patient."""

    __tablename__ = "studies"

    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    patient_id: Mapped[int] = mapped_column(ForeignKey("patients.id", ondelete="CASCADE"), nullable=False, index=True)
    study_uid: Mapped[str] = mapped_column(String(128), unique=True, nullable=False, index=True)
    modality: Mapped[str] = mapped_column(String(32), default="CT", nullable=False)
    source_format: Mapped[str] = mapped_column(String(32), default="NIfTI", nullable=False)
    source_path: Mapped[str] = mapped_column(String(512), nullable=False)
    dimensions_zyx: Mapped[list[int]] = mapped_column(JSON, default=list, nullable=False)
    voxel_spacing_mm: Mapped[list[float]] = mapped_column(JSON, default=list, nullable=False)
    orientation_code: Mapped[str] = mapped_column(String(16), default="LPS", nullable=False)
    created_at: Mapped[datetime] = mapped_column(DateTime(timezone=True), default=_utcnow, nullable=False)

    patient: Mapped[Patient] = relationship(back_populates="studies")
    models: Mapped[list[ModelPackage]] = relationship(back_populates="study", cascade="all, delete-orphan")


class ModelPackage(Base):
    """Registered 3D glTF patient_model/ package directory on disk."""

    __tablename__ = "model_packages"

    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    study_id: Mapped[int] = mapped_column(ForeignKey("studies.id", ondelete="CASCADE"), nullable=False, index=True)
    name: Mapped[str] = mapped_column(String(160), nullable=False)
    package_dir: Mapped[str] = mapped_column(String(512), nullable=False)
    coordinate_convention: Mapped[str] = mapped_column(String(128), default="glTF 2.0 +Y up (m)", nullable=False)
    units: Mapped[str] = mapped_column(String(16), default="m", nullable=False)
    has_synthetic_structures: Mapped[bool] = mapped_column(Boolean, default=False, nullable=False)
    created_at: Mapped[datetime] = mapped_column(DateTime(timezone=True), default=_utcnow, nullable=False)

    study: Mapped[Study] = relationship(back_populates="models")


class SessionRecord(Base):
    """Interactive review/simulation session tied to a patient, study, and 3D model."""

    __tablename__ = "sessions"

    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    patient_id: Mapped[int] = mapped_column(ForeignKey("patients.id", ondelete="CASCADE"), nullable=False, index=True)
    study_id: Mapped[int] = mapped_column(ForeignKey("studies.id", ondelete="CASCADE"), nullable=False, index=True)
    model_id: Mapped[int] = mapped_column(ForeignKey("model_packages.id", ondelete="CASCADE"), nullable=False, index=True)
    operator_name: Mapped[str] = mapped_column(String(120), default="Clinician/Engineer", nullable=False)
    notes: Mapped[str] = mapped_column(Text, default="", nullable=False)
    created_at: Mapped[datetime] = mapped_column(DateTime(timezone=True), default=_utcnow, nullable=False)

    events: Mapped[list[SessionEvent]] = relationship(
        back_populates="session",
        cascade="all, delete-orphan",
        order_by="SessionEvent.timestamp",
    )


class SessionEvent(Base):
    """Structured event emitted during a 3D viewer/simulation session."""

    __tablename__ = "session_events"

    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    session_id: Mapped[int] = mapped_column(ForeignKey("sessions.id", ondelete="CASCADE"), nullable=False, index=True)
    event_type: Mapped[str] = mapped_column(String(64), nullable=False, index=True)
    structure_name: Mapped[str | None] = mapped_column(String(128), nullable=True)
    payload: Mapped[dict[str, Any]] = mapped_column(JSON, default=dict, nullable=False)
    timestamp: Mapped[datetime] = mapped_column(DateTime(timezone=True), default=_utcnow, nullable=False)

    session: Mapped[SessionRecord] = relationship(back_populates="events")


class ReportRecord(Base):
    """Generated PDF report artifact metadata."""

    __tablename__ = "reports"

    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    session_id: Mapped[int] = mapped_column(ForeignKey("sessions.id", ondelete="CASCADE"), nullable=False, index=True)
    patient_id: Mapped[int] = mapped_column(ForeignKey("patients.id", ondelete="CASCADE"), nullable=False)
    model_id: Mapped[int] = mapped_column(ForeignKey("model_packages.id", ondelete="CASCADE"), nullable=False)
    title: Mapped[str] = mapped_column(String(200), nullable=False)
    file_path: Mapped[str] = mapped_column(String(512), nullable=False)
    file_size_bytes: Mapped[int] = mapped_column(Integer, nullable=False)
    created_at: Mapped[datetime] = mapped_column(DateTime(timezone=True), default=_utcnow, nullable=False)
