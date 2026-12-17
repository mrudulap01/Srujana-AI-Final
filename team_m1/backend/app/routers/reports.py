import uuid

from fastapi import APIRouter, Depends, HTTPException, Response
from sqlalchemy import select
from sqlalchemy.orm import Session

from .. import models, schemas
from ..database import get_db
from ..metrics import compute_metrics
from ..security import require
from .sessions import get_session

router = APIRouter(prefix="/api/reports", tags=["reports"])


def report_out(r: models.Report, db: Session) -> schemas.ReportOut:
    s = db.get(models.SimSession, r.session_pk)
    st = db.get(models.Study, s.study_pk)
    pt = db.get(models.Patient, st.patient_pk)
    return schemas.ReportOut(report_id=r.report_id, session_id=s.session_id, study_id=st.study_id,
                             patient_id=pt.patient_id, procedure=s.procedure, created_utc=r.created_utc,
                             summary=r.summary)


@router.post("", response_model=schemas.ReportOut, status_code=201, dependencies=[Depends(require("doctor", "service"))])
def generate_report(body: schemas.ReportCreate, db: Session = Depends(get_db)):
    s = get_session(db, body.session_id)
    evs = [dict(event_type=e.event_type, timestamp=e.timestamp, instrument_id=e.instrument_id,
                position=e.position, parameters=e.parameters)
           for e in db.scalars(select(models.SimEvent).where(models.SimEvent.session_pk == s.id))]
    stone_vol = None
    if s.model_pk:
        meta = db.get(models.ModelPackage, s.model_pk).metadata_json
        vols = [st["measurements"]["volume_mm3"] for st in meta.get("structures", []) if st.get("type") == "stone"]
        stone_vol = sum(vols) if vols else None
    summary = compute_metrics(evs, started=s.started_utc, ended=s.ended_utc, initial_stone_volume_mm3=stone_vol)
    summary["session_status"] = s.status
    if s.model_pk and db.get(models.ModelPackage, s.model_pk).is_synthetic:
        summary["data_warning"] = "SYNTHETIC / TEST anatomy was used in this session"
    r = models.Report(report_id="REPORT-" + uuid.uuid4().hex[:8].upper(), session_pk=s.id, summary=summary)
    db.add(r)
    db.commit()
    return report_out(r, db)


@router.get("", response_model=list[schemas.ReportOut], dependencies=[Depends(require("doctor", "service"))])
def list_reports(session_id: str | None = None, patient_id: str | None = None, skip: int = 0, limit: int = 200,
                 db: Session = Depends(get_db)):
    q = (select(models.Report)
         .join(models.SimSession, models.Report.session_pk == models.SimSession.id)
         .join(models.Study, models.SimSession.study_pk == models.Study.id))
    if session_id:
        q = q.where(models.SimSession.session_id == session_id)
    if patient_id:
        q = q.join(models.Patient, models.Study.patient_pk == models.Patient.id).where(models.Patient.patient_id == patient_id)
    q = q.order_by(models.Report.id.desc()).offset(max(skip, 0)).limit(min(max(limit, 1), 500))
    return [report_out(r, db) for r in db.scalars(q)]


@router.get("/{report_id}", response_model=schemas.ReportOut, dependencies=[Depends(require("doctor", "service"))])
def read_report(report_id: str, db: Session = Depends(get_db)):
    r = db.scalar(select(models.Report).where(models.Report.report_id == report_id))
    if not r:
        raise HTTPException(404, "report not found")
    return report_out(r, db)


@router.get("/{report_id}/pdf", dependencies=[Depends(require("doctor", "service"))])
def report_pdf(report_id: str, db: Session = Depends(get_db)):
    """Printable PDF (SRS 10.3)."""
    from ..report_pdf import build_pdf
    r = db.scalar(select(models.Report).where(models.Report.report_id == report_id))
    if not r:
        raise HTTPException(404, "report not found")
    out = report_out(r, db)
    data = build_pdf({**out.model_dump(mode="json")})
    return Response(data, media_type="application/pdf",
                    headers={"Content-Disposition": f'attachment; filename="{report_id}.pdf"'})
