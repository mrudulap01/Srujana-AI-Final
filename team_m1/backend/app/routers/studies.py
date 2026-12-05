from fastapi import APIRouter, Depends, File, HTTPException, UploadFile
from sqlalchemy import select
from sqlalchemy.orm import Session

from .. import models, schemas, storage
from ..database import get_db
from ..security import require
from .patients import study_out

router = APIRouter(prefix="/api/studies", tags=["studies"])


def get_study(db: Session, study_id: str) -> models.Study:
    s = db.scalar(select(models.Study).where(models.Study.study_id == study_id))
    if not s:
        raise HTTPException(404, f"study {study_id} not found")
    return s


@router.post("", response_model=schemas.StudyOut, status_code=201, dependencies=[Depends(require("service"))])
def register_study(body: schemas.StudyCreate, db: Session = Depends(get_db)):
    p = db.scalar(select(models.Patient).where(models.Patient.patient_id == body.patient_id))
    if not p:
        raise HTTPException(404, f"patient {body.patient_id} not found")
    sid = body.study_id
    if sid is None:
        n = db.query(models.Study).count() + 1
        sid = f"STUDY-{n:03d}"
        while db.scalar(select(models.Study).where(models.Study.study_id == sid)):
            n += 1
            sid = f"STUDY-{n:03d}"
    elif db.scalar(select(models.Study).where(models.Study.study_id == sid)):
        raise HTTPException(409, f"study {sid} already exists")
    s = models.Study(study_id=sid, patient_pk=p.id, scan_date=body.scan_date, radiology_report=body.radiology_report,
                     ct_file_reference=f"{sid}/")
    db.add(s)
    db.commit()
    return study_out(s)


@router.get("", response_model=list[schemas.StudyOut], dependencies=[Depends(require("doctor", "service"))])
def list_studies(patient_id: str | None = None, status: str | None = None, db: Session = Depends(get_db)):
    q = select(models.Study).order_by(models.Study.id)
    if patient_id:
        q = q.join(models.Patient).where(models.Patient.patient_id == patient_id)
    if status:
        q = q.where(models.Study.status == status)
    return [study_out(s) for s in db.scalars(q)]


@router.get("/{study_id}", response_model=schemas.StudyOut, dependencies=[Depends(require("doctor", "service"))])
def study_detail(study_id: str, db: Session = Depends(get_db)):
    return study_out(get_study(db, study_id))


@router.post("/{study_id}/upload", response_model=schemas.StudyOut, dependencies=[Depends(require("service"))])
async def upload_dicom_zip(study_id: str, file: UploadFile = File(...), db: Session = Depends(get_db)):
    """Upload a ZIP of the DICOM files. Large files are streamed to managed storage, never held in memory."""
    s = get_study(db, study_id)
    if s.status in ("processing", "validating"):
        raise HTTPException(409, "study is being processed")
    base = storage.study_dir(study_id)
    tmp = base / "upload.zip"
    await storage.save_upload(file, tmp)
    try:
        n = storage.safe_extract_zip(tmp, base / "incoming")
    finally:
        tmp.unlink(missing_ok=True)
    if n == 0:
        raise HTTPException(400, "zip contains no files")
    s.status, s.status_message = "uploaded", f"{n} files received"
    db.commit()
    return study_out(s)


@router.post("/{study_id}/radiology-report", response_model=schemas.StudyOut, dependencies=[Depends(require("service"))])
async def upload_radiology_report(study_id: str, file: UploadFile = File(...), db: Session = Depends(get_db)):
    """Attach the radiology report: a PDF (stored as a file) or plain text (stored in the record). Max 20 MB."""
    s = get_study(db, study_id)
    data = await file.read(20 * 1024 * 1024 + 1)
    if len(data) > 20 * 1024 * 1024:
        raise HTTPException(413, "report larger than 20 MB")
    if data.startswith(b"%PDF-"):
        dest = storage.study_dir(study_id) / "reports" / "radiology.pdf"
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        s.radiology_report_file = f"{study_id}/reports/radiology.pdf"
    else:
        try:
            text = data.decode("utf-8")
        except UnicodeDecodeError:
            raise HTTPException(415, "report must be a PDF or UTF-8 text")
        if len(text) > 20000:
            raise HTTPException(413, "text report longer than 20000 characters; upload it as PDF")
        s.radiology_report = text
    db.commit()
    return study_out(s)
