from sqlalchemy import create_engine
from sqlalchemy.orm import DeclarativeBase, sessionmaker

from . import config


class Base(DeclarativeBase):
    pass


_kwargs = {"connect_args": {"check_same_thread": False}} if config.DATABASE_URL.startswith("sqlite") else {"pool_pre_ping": True}
engine = create_engine(config.DATABASE_URL, **_kwargs)
SessionLocal = sessionmaker(bind=engine, autoflush=False, expire_on_commit=False)


def get_db():
    db = SessionLocal()
    try:
        yield db
    finally:
        db.close()


def init_db():
    from sqlalchemy import text
    from . import models  # noqa: F401  (register tables)
    Base.metadata.create_all(bind=engine)
    if config.DATABASE_URL.startswith("sqlite"):
        with engine.begin() as conn:
            cols = {row[1] for row in conn.execute(text("PRAGMA table_info(patient_profiles)"))}
            if cols:
                if "display_name" not in cols:
                    conn.execute(text("ALTER TABLE patient_profiles ADD COLUMN display_name VARCHAR(128)"))
                if "disease" not in cols:
                    conn.execute(text("ALTER TABLE patient_profiles ADD COLUMN disease VARCHAR(128)"))
