from fastapi import APIRouter, Depends, HTTPException
from sqlalchemy import func, select
from sqlalchemy.orm import Session

from .. import models, schemas
from ..database import get_db
from ..security import require

router = APIRouter(prefix="/api/patients", tags=["patients"])


def study_out(s: models.Study) -> schemas.StudyOut:
    d = schemas.StudyOut.model_validate({**{c.name: getattr(s, c.name) for c in s.__table__.columns},
                                         "patient_id": s.patient.patient_id})
    return d


@router.post("", response_model=schemas.PatientOut, status_code=201, dependencies=[Depends(require("service"))])
def register_patient(body: schemas.PatientCreate, db: Session = Depends(get_db)):
    pid = body.patient_id
    if pid is None:
        n = db.scalar(select(func.coalesce(func.max(models.Patient.id), 0))) + 1
        pid = f"ST-P{n:03d}"
        while db.scalar(select(models.Patient).where(models.Patient.patient_id == pid)):
            n += 1
            pid = f"ST-P{n:03d}"
    elif db.scalar(select(models.Patient).where(models.Patient.patient_id == pid)):
        raise HTTPException(409, f"patient {pid} already exists")
    p = models.Patient(patient_id=pid, age_years=body.age_years, sex=body.sex)
    db.add(p)
    db.commit()
    return p


@router.get("", response_model=list[schemas.PatientOut], dependencies=[Depends(require("doctor", "service"))])
def list_patients(skip: int = 0, limit: int = 100, db: Session = Depends(get_db)):
    q = select(models.Patient).order_by(models.Patient.id).offset(max(skip, 0)).limit(min(max(limit, 1), 500))
    return list(db.scalars(q))


@router.get("/{patient_id}", response_model=schemas.PatientDetail, dependencies=[Depends(require("doctor", "service"))])
def patient_detail(patient_id: str, db: Session = Depends(get_db)):
    p = db.scalar(select(models.Patient).where(models.Patient.patient_id == patient_id))
    if not p:
        raise HTTPException(404, "patient not found")
    return schemas.PatientDetail.model_validate(
        {"patient_id": p.patient_id, "age_years": p.age_years, "sex": p.sex, "created_utc": p.created_utc,
         "studies": [study_out(s) for s in p.studies]})
