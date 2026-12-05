"""SQLAlchemy database configuration (SQLite default, PostgreSQL drop-in via SURGITWIN_DATABASE_URL)."""

from __future__ import annotations

import os
from pathlib import Path
from typing import Generator

from sqlalchemy import Engine, create_engine
from sqlalchemy.orm import DeclarativeBase, Session, sessionmaker

DEFAULT_SQLITE_PATH = Path(__file__).resolve().parent.parent / "data" / "surgitwin.db"


def get_database_url() -> str:
    """Return configured database URL (SQLite by default; PostgreSQL drop-in compatible)."""
    return os.environ.get("SURGITWIN_DATABASE_URL", f"sqlite:///{DEFAULT_SQLITE_PATH.as_posix()}")


def create_db_engine(database_url: str | None = None) -> Engine:
    """Create a SQLAlchemy Engine for SQLite or PostgreSQL."""
    url = database_url or get_database_url()
    connect_args: dict[str, object] = {}
    if url.startswith("sqlite"):
        connect_args["check_same_thread"] = False
        if url.startswith("sqlite:///") and not url.startswith("sqlite:///:memory:"):
            db_file = Path(url.replace("sqlite:///", "", 1))
            db_file.parent.mkdir(parents=True, exist_ok=True)
    return create_engine(url, connect_args=connect_args, future=True)


class Base(DeclarativeBase):
    """Base declarative class for SurgiTwin ORM models."""


engine = create_db_engine()
SessionLocal = sessionmaker(bind=engine, autoflush=False, autocommit=False, expire_on_commit=False)


def init_db(target_engine: Engine | None = None) -> None:
    """Create all database tables if they do not exist."""
    import backend.models  # noqa: F401

    Base.metadata.create_all(bind=target_engine or engine)


def get_db() -> Generator[Session, None, None]:
    """FastAPI dependency yielding a scoped SQLAlchemy Session."""
    db = SessionLocal()
    try:
        yield db
    finally:
        db.close()
