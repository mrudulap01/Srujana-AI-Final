"""Simulation sessions + Contract 4 event recording (Member 4 -> Member 1)."""
import datetime as dt
import uuid

from fastapi import APIRouter, Depends, HTTPException
from sqlalchemy import func, select
from sqlalchemy.orm import Session

from .. import models, schemas
from ..database import get_db
from ..security import require
from .studies import get_study

router = APIRouter(prefix="/api/sessions", tags=["sessions"])
MAX_BATCH = 1000


def get_session(db: Session, session_id: str) -> models.SimSession:
    s = db.scalar(select(models.SimSession).where(models.SimSession.session_id == session_id))
    if not s:
        raise HTTPException(404, f"session {session_id} not found")
    return s


def session_out(s: models.SimSession, db: Session) -> schemas.SessionOut:
    st = db.get(models.Study, s.study_pk)
    pt = db.get(models.Patient, st.patient_pk) if st else None
    mp = db.get(models.ModelPackage, s.model_pk) if s.model_pk else None
    n = db.scalar(select(func.count()).select_from(models.SimEvent).where(models.SimEvent.session_pk == s.id))
    return schemas.SessionOut(session_id=s.session_id, study_id=st.study_id,
                              patient_id=pt.patient_id if pt else None,
                              model_id=mp.model_id if mp else None,
                              procedure=s.procedure, status=s.status, started_utc=s.started_utc,
                              ended_utc=s.ended_utc, event_count=n)


@router.get("", response_model=list[schemas.SessionOut], dependencies=[Depends(require("doctor", "service"))])
def list_sessions(patient_id: str | None = None, study_id: str | None = None, skip: int = 0, limit: int = 200,
                  db: Session = Depends(get_db)):
    q = select(models.SimSession).join(models.Study, models.SimSession.study_pk == models.Study.id)
    if patient_id:
        q = q.join(models.Patient, models.Study.patient_pk == models.Patient.id).where(models.Patient.patient_id == patient_id)
    if study_id:
        q = q.where(models.Study.study_id == study_id)
    q = q.order_by(models.SimSession.id.desc()).offset(max(skip, 0)).limit(min(max(limit, 1), 500))
    return [session_out(s, db) for s in db.scalars(q)]


@router.post("", response_model=schemas.SessionOut, status_code=201, dependencies=[Depends(require("doctor", "service"))])
def create_session(body: schemas.SessionCreate, db: Session = Depends(get_db)):
    st = get_study(db, body.study_id)
    mp = None
    if body.model_id:
        mp = db.scalar(select(models.ModelPackage).where(models.ModelPackage.model_id == body.model_id))
        if not mp or mp.study_pk != st.id:
            raise HTTPException(422, "model_id does not belong to this study")
    else:  # default: newest model of the study; None is allowed (Member 4 can work on temporary anatomy)
        mp = db.scalar(select(models.ModelPackage).where(models.ModelPackage.study_pk == st.id)
                       .order_by(models.ModelPackage.id.desc()))
    s = models.SimSession(session_id="SESSION-" + uuid.uuid4().hex[:8].upper(), study_pk=st.id,
                          model_pk=mp.id if mp else None, procedure=body.procedure)
    db.add(s)
    db.commit()
    return session_out(s, db)


@router.get("/{session_id}", response_model=schemas.SessionOut, dependencies=[Depends(require("doctor", "service"))])
def read_session(session_id: str, db: Session = Depends(get_db)):
    return session_out(get_session(db, session_id), db)


@router.post("/{session_id}/events", status_code=201, dependencies=[Depends(require("doctor", "service"))])
def save_events(session_id: str, body: schemas.EventIn | list[schemas.EventIn], db: Session = Depends(get_db)):
    """Accepts ONE event or a LIST (batch up to 1000) - the simulator should batch high-frequency events."""
    s = get_session(db, session_id)
    if s.status != "active":
        raise HTTPException(409, f"session is {s.status}; events can only be added to an active session")
    events = body if isinstance(body, list) else [body]
    if not events or len(events) > MAX_BATCH:
        raise HTTPException(422, f"send between 1 and {MAX_BATCH} events per request")
    for e in events:
        if e.session_id is not None and e.session_id != session_id:
            raise HTTPException(422, f"event.session_id {e.session_id} != URL session {session_id}")
    db.add_all([models.SimEvent(session_pk=s.id, event_type=e.event_type, timestamp=e.timestamp,
                                instrument_id=e.instrument_id, position=e.position, parameters=e.event_parameters)
                for e in events])
    db.commit()
    return {"session_id": session_id, "accepted": len(events)}


@router.get("/{session_id}/events", response_model=list[schemas.EventOut],
            dependencies=[Depends(require("doctor", "service"))])
def list_events(session_id: str, skip: int = 0, limit: int = 1000, event_type: str | None = None,
                db: Session = Depends(get_db)):
    s = get_session(db, session_id)
    q = select(models.SimEvent).where(models.SimEvent.session_pk == s.id)
    if event_type:
        q = q.where(models.SimEvent.event_type == event_type)
    q = q.order_by(models.SimEvent.timestamp, models.SimEvent.seq).offset(max(skip, 0)).limit(min(max(limit, 1), 5000))
    return [schemas.EventOut(seq=e.seq, event_type=e.event_type, timestamp=e.timestamp, instrument_id=e.instrument_id,
                             position=e.position, event_parameters=e.parameters) for e in db.scalars(q)]


@router.post("/{session_id}/end", response_model=schemas.SessionOut, dependencies=[Depends(require("doctor", "service"))])
def end_session(session_id: str, outcome: str = "completed", db: Session = Depends(get_db)):
    if outcome not in ("completed", "aborted"):
        raise HTTPException(422, "outcome must be 'completed' or 'aborted'")
    s = get_session(db, session_id)
    if s.status != "active":
        raise HTTPException(409, f"session already {s.status}")
    s.status, s.ended_utc = outcome, dt.datetime.now(dt.timezone.utc)
    db.commit()
    return session_out(s, db)
