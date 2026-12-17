"""SQLAlchemy tables. Only pseudonymised data is stored: no names, no DOB, no MRN."""
import datetime as dt

from sqlalchemy import JSON, DateTime, Float, ForeignKey, Integer, String, Text
from sqlalchemy.orm import Mapped, mapped_column, relationship

from .database import Base


def now():
    return dt.datetime.now(dt.timezone.utc)


class Patient(Base):
    __tablename__ = "patients"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    patient_id: Mapped[str] = mapped_column(String(40), unique=True, index=True)   # ST-P001
    age_years: Mapped[int | None] = mapped_column(Integer, nullable=True)
    sex: Mapped[str | None] = mapped_column(String(10), nullable=True)
    created_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)
    studies: Mapped[list["Study"]] = relationship(back_populates="patient")
    profile: Mapped["PatientProfile | None"] = relationship(
        back_populates="patient", uselist=False, cascade="all, delete-orphan"
    )


class PatientProfile(Base):
    """Pseudonymised clinical intake metadata (no real patient names, DOB, or MRNs)."""
    __tablename__ = "patient_profiles"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    patient_pk: Mapped[int] = mapped_column(ForeignKey("patients.id"), unique=True, index=True)
    display_name: Mapped[str | None] = mapped_column(String(128), nullable=True)
    disease: Mapped[str | None] = mapped_column(String(128), nullable=True)
    affected_side: Mapped[str | None] = mapped_column(String(16), nullable=True)
    stone_size_mm: Mapped[float | None] = mapped_column(Float, nullable=True)
    stone_location: Mapped[str | None] = mapped_column(String(64), nullable=True)
    density_hu: Mapped[float | None] = mapped_column(Float, nullable=True)
    hydronephrosis: Mapped[str | None] = mapped_column(String(32), nullable=True)
    symptoms: Mapped[str | None] = mapped_column(String(128), nullable=True)
    referring_physician: Mapped[str | None] = mapped_column(String(128), nullable=True)
    allergies: Mapped[str | None] = mapped_column(String(255), nullable=True)
    clinical_notes: Mapped[str | None] = mapped_column(Text, nullable=True)
    study_description: Mapped[str | None] = mapped_column(String(255), nullable=True)
    attached_files: Mapped[list | None] = mapped_column(JSON, default=list)
    updated_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)
    patient: Mapped[Patient] = relationship(back_populates="profile")


class Study(Base):
    __tablename__ = "studies"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    study_id: Mapped[str] = mapped_column(String(64), unique=True, index=True)     # STUDY-001
    patient_pk: Mapped[int] = mapped_column(ForeignKey("patients.id"), index=True)
    scan_date: Mapped[dt.date | None] = mapped_column(nullable=True)
    status: Mapped[str] = mapped_column(String(32), default="registered")
    # registered -> uploaded -> validating -> processing -> processed | validation_failed | failed
    model_status: Mapped[str] = mapped_column(String(32), default="pending")        # pending | ready
    ct_file_reference: Mapped[str] = mapped_column(String(255), default="")        # relative to STORAGE_ROOT
    radiology_report: Mapped[str | None] = mapped_column(Text, nullable=True)
    radiology_report_file: Mapped[str | None] = mapped_column(String(255), nullable=True)   # uploaded PDF, relative path
    series_uid: Mapped[str | None] = mapped_column(String(128), nullable=True)
    contrast_phase: Mapped[str | None] = mapped_column(String(32), nullable=True)
    status_message: Mapped[str | None] = mapped_column(Text, nullable=True)
    created_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)
    patient: Mapped[Patient] = relationship(back_populates="studies")


class ProcessingJob(Base):
    __tablename__ = "processing_jobs"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    job_id: Mapped[str] = mapped_column(String(40), unique=True, index=True)
    study_pk: Mapped[int] = mapped_column(ForeignKey("studies.id"), index=True)
    status: Mapped[str] = mapped_column(String(32), default="queued")  # queued|running|processed|validation_failed|failed
    error_code: Mapped[str | None] = mapped_column(String(64), nullable=True)
    message: Mapped[str | None] = mapped_column(Text, nullable=True)
    options: Mapped[dict] = mapped_column(JSON, default=dict)
    result: Mapped[dict | None] = mapped_column(JSON, nullable=True)
    created_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)
    finished_utc: Mapped[dt.datetime | None] = mapped_column(DateTime(timezone=True), nullable=True)


class ModelPackage(Base):
    __tablename__ = "model_packages"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    model_id: Mapped[str] = mapped_column(String(40), unique=True, index=True)
    study_pk: Mapped[int] = mapped_column(ForeignKey("studies.id"), index=True)
    path: Mapped[str] = mapped_column(String(255))                  # relative to STORAGE_ROOT
    is_synthetic: Mapped[bool] = mapped_column(default=False)
    metadata_json: Mapped[dict] = mapped_column(JSON)               # parsed metadata.json (Contract 3)
    created_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)


class Stone(Base):
    """SRS 12.5. One row per stone structure in a registered model package (derived from metadata.json)."""
    __tablename__ = "stones"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    model_pk: Mapped[int] = mapped_column(ForeignKey("model_packages.id"), index=True)
    stone_id: Mapped[str] = mapped_column(String(64))                 # e.g. stone_001
    parent_kidney: Mapped[str | None] = mapped_column(String(64), nullable=True)
    volume_mm3: Mapped[float | None] = mapped_column(Float, nullable=True)
    max_diameter_mm: Mapped[float | None] = mapped_column(Float, nullable=True)
    mean_hu: Mapped[float | None] = mapped_column(Float, nullable=True)
    centroid_mm: Mapped[list | None] = mapped_column(JSON, nullable=True)   # patient RAS mm
    composition: Mapped[str | None] = mapped_column(String(64), nullable=True)  # only if known


class SimSession(Base):
    __tablename__ = "sim_sessions"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    session_id: Mapped[str] = mapped_column(String(40), unique=True, index=True)
    study_pk: Mapped[int] = mapped_column(ForeignKey("studies.id"), index=True)
    model_pk: Mapped[int | None] = mapped_column(ForeignKey("model_packages.id"), nullable=True)
    procedure: Mapped[str] = mapped_column(String(16), default="RIRS")
    status: Mapped[str] = mapped_column(String(16), default="active")   # active | completed | aborted
    started_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)
    ended_utc: Mapped[dt.datetime | None] = mapped_column(DateTime(timezone=True), nullable=True)
    events: Mapped[list["SimEvent"]] = relationship(back_populates="session", order_by="SimEvent.seq")


class SimEvent(Base):
    __tablename__ = "sim_events"
    seq: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)   # arrival order
    session_pk: Mapped[int] = mapped_column(ForeignKey("sim_sessions.id"), index=True)
    event_type: Mapped[str] = mapped_column(String(40), index=True)
    timestamp: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True))           # simulator clock
    instrument_id: Mapped[str | None] = mapped_column(String(64), nullable=True)
    position: Mapped[list | None] = mapped_column(JSON, nullable=True)               # [x,y,z] Unity metres
    parameters: Mapped[dict] = mapped_column(JSON, default=dict)
    received_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)
    session: Mapped[SimSession] = relationship(back_populates="events")


class Report(Base):
    __tablename__ = "reports"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    report_id: Mapped[str] = mapped_column(String(40), unique=True, index=True)
    session_pk: Mapped[int] = mapped_column(ForeignKey("sim_sessions.id"), index=True)
    summary: Mapped[dict] = mapped_column(JSON)
    created_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)


class User(Base):
    """SRS 12.1. Staff accounts only (never patients). Passwords are scrypt-hashed."""
    __tablename__ = "users"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    username: Mapped[str] = mapped_column(String(64), unique=True, index=True)
    password_hash: Mapped[str] = mapped_column(String(255))
    role: Mapped[str] = mapped_column(String(16), default="doctor")
    active: Mapped[bool] = mapped_column(default=True)
    created_utc: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)


class AuditLog(Base):
    __tablename__ = "audit_log"
    id: Mapped[int] = mapped_column(Integer, primary_key=True)
    ts: Mapped[dt.datetime] = mapped_column(DateTime(timezone=True), default=now)
    actor: Mapped[str] = mapped_column(String(64))
    role: Mapped[str] = mapped_column(String(16))
    method: Mapped[str] = mapped_column(String(8))
    path: Mapped[str] = mapped_column(String(255))
    status_code: Mapped[int] = mapped_column(Integer)
