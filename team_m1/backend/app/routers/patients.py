import shutil

from fastapi import APIRouter, Depends, HTTPException
from sqlalchemy import delete, func, select
from sqlalchemy.orm import Session

from .. import models, schemas, storage
from ..database import get_db
from ..security import require

router = APIRouter(prefix="/api/patients", tags=["patients"])


def profile_dict(pr: models.PatientProfile | None) -> dict | None:
    if pr is None:
        return None
    return {
        "display_name": pr.display_name,
        "disease": pr.disease,
        "affected_side": pr.affected_side,
        "stone_size_mm": pr.stone_size_mm,
        "stone_location": pr.stone_location,
        "density_hu": pr.density_hu,
        "hydronephrosis": pr.hydronephrosis,
        "symptoms": pr.symptoms,
        "referring_physician": pr.referring_physician,
        "allergies": pr.allergies,
        "clinical_notes": pr.clinical_notes,
        "study_description": pr.study_description,
        "attached_files": list(pr.attached_files or []),
    }


def patient_out(p: models.Patient) -> schemas.PatientOut:
    return schemas.PatientOut(
        patient_id=p.patient_id,
        age_years=p.age_years,
        sex=p.sex,
        created_utc=p.created_utc,
        profile=profile_dict(p.profile),
    )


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
    db.flush()
    profile_fields = (
        body.display_name, body.disease,
        body.affected_side, body.stone_size_mm, body.stone_location, body.density_hu,
        body.hydronephrosis, body.symptoms, body.referring_physician, body.allergies,
        body.clinical_notes, body.study_description,
    )
    if any(v is not None for v in profile_fields):
        db.add(models.PatientProfile(
            patient_pk=p.id,
            display_name=body.display_name,
            disease=body.disease,
            affected_side=body.affected_side.capitalize() if body.affected_side else None,
            stone_size_mm=body.stone_size_mm,
            stone_location=body.stone_location,
            density_hu=body.density_hu,
            hydronephrosis=body.hydronephrosis,
            symptoms=body.symptoms,
            referring_physician=body.referring_physician,
            allergies=body.allergies,
            clinical_notes=body.clinical_notes,
            study_description=body.study_description,
            attached_files=[],
        ))
    db.commit()
    db.refresh(p)
    return patient_out(p)


@router.delete("/{patient_id}", dependencies=[Depends(require("service"))])
def delete_patient(patient_id: str, db: Session = Depends(get_db)):
    """Cascade-delete a patient, all studies, models, simulation sessions, events, reports, and disk files."""
    p = db.scalar(select(models.Patient).where(models.Patient.patient_id == patient_id))
    if not p:
        raise HTTPException(404, "patient not found")

    studies = list(db.scalars(select(models.Study).where(models.Study.patient_pk == p.id)))
    study_pks = [s.id for s in studies]
    study_ids = [s.study_id for s in studies]

    sessions_removed = 0
    reports_removed = 0
    models_removed = 0

    if study_pks:
        sessions = list(db.scalars(select(models.SimSession).where(models.SimSession.study_pk.in_(study_pks))))
        session_pks = [ss.id for ss in sessions]
        sessions_removed = len(session_pks)

        if session_pks:
            res_rep = db.execute(delete(models.Report).where(models.Report.session_pk.in_(session_pks)))
            reports_removed = int(res_rep.rowcount or 0)
            db.execute(delete(models.SimEvent).where(models.SimEvent.session_pk.in_(session_pks)))
            db.execute(delete(models.SimSession).where(models.SimSession.id.in_(session_pks)))

        pkgs = list(db.scalars(select(models.ModelPackage).where(models.ModelPackage.study_pk.in_(study_pks))))
        pkg_pks = [pk.id for pk in pkgs]
        models_removed = len(pkg_pks)
        if pkg_pks:
            db.execute(delete(models.Stone).where(models.Stone.model_pk.in_(pkg_pks)))
            db.execute(delete(models.ModelPackage).where(models.ModelPackage.id.in_(pkg_pks)))

        db.execute(delete(models.ProcessingJob).where(models.ProcessingJob.study_pk.in_(study_pks)))
        db.execute(delete(models.Study).where(models.Study.id.in_(study_pks)))

    db.execute(delete(models.PatientProfile).where(models.PatientProfile.patient_pk == p.id))
    db.delete(p)
    db.commit()

    dirs_removed = 0
    for sid in study_ids:
        try:
            d = storage.study_dir(sid)
            if d.exists():
                shutil.rmtree(d, ignore_errors=True)
                dirs_removed += 1
        except Exception:
            pass

    return {
        "deleted": True,
        "patient_id": patient_id,
        "studies_removed": study_ids,
        "models_removed": models_removed,
        "sessions_removed": sessions_removed,
        "reports_removed": reports_removed,
        "dirs_removed": dirs_removed,
    }


@router.get("", response_model=list[schemas.PatientOut], dependencies=[Depends(require("doctor", "service"))])
def list_patients(skip: int = 0, limit: int = 100, db: Session = Depends(get_db)):
    q = select(models.Patient).order_by(models.Patient.id).offset(max(skip, 0)).limit(min(max(limit, 1), 500))
    return [patient_out(p) for p in db.scalars(q)]


@router.get("/{patient_id}", response_model=schemas.PatientDetail, dependencies=[Depends(require("doctor", "service"))])
def patient_detail(patient_id: str, db: Session = Depends(get_db)):
    p = db.scalar(select(models.Patient).where(models.Patient.patient_id == patient_id))
    if not p:
        raise HTTPException(404, "patient not found")
    return schemas.PatientDetail.model_validate(
        {"patient_id": p.patient_id, "age_years": p.age_years, "sex": p.sex, "created_utc": p.created_utc,
         "profile": profile_dict(p.profile), "studies": [study_out(s) for s in p.studies]})


@router.put("/{patient_id}/profile", response_model=schemas.PatientOut, dependencies=[Depends(require("service"))])
def update_patient_profile(patient_id: str, body: schemas.PatientProfileData, db: Session = Depends(get_db)):
    p = db.scalar(select(models.Patient).where(models.Patient.patient_id == patient_id))
    if not p:
        raise HTTPException(404, "patient not found")
    pr = p.profile
    if pr is None:
        pr = models.PatientProfile(patient_pk=p.id, attached_files=[])
        db.add(pr)
    for field in (
        "display_name", "disease",
        "affected_side", "stone_size_mm", "stone_location", "density_hu",
        "hydronephrosis", "symptoms", "referring_physician", "allergies",
        "clinical_notes", "study_description",
    ):
        val = getattr(body, field)
        if val is not None:
            if field == "affected_side":
                val = val.capitalize()
            setattr(pr, field, val)
    if body.attached_files is not None:
        existing = list(pr.attached_files or [])
        for name in body.attached_files:
            if name and name not in existing:
                existing.append(name)
        pr.attached_files = existing
    pr.updated_utc = models.now()
    db.commit()
    db.refresh(p)
    return patient_out(p)


@router.delete("/{patient_id}", dependencies=[Depends(require("service"))])
def delete_patient(patient_id: str, db: Session = Depends(get_db)):
    """Cascade-delete a patient, all studies, models, simulation sessions, events, reports, and disk files."""
    p = db.scalar(select(models.Patient).where(models.Patient.patient_id == patient_id))
    if not p:
        raise HTTPException(404, "patient not found")

    studies = list(db.scalars(select(models.Study).where(models.Study.patient_pk == p.id)))
    study_pks = [s.id for s in studies]
    study_ids = [s.study_id for s in studies]

    sessions_removed = 0
    reports_removed = 0
    models_removed = 0

    if study_pks:
        sessions = list(db.scalars(select(models.SimSession).where(models.SimSession.study_pk.in_(study_pks))))
        session_pks = [ss.id for ss in sessions]
        sessions_removed = len(session_pks)

        if session_pks:
            res_rep = db.execute(delete(models.Report).where(models.Report.session_pk.in_(session_pks)))
            reports_removed = int(res_rep.rowcount or 0)
            db.execute(delete(models.SimEvent).where(models.SimEvent.session_pk.in_(session_pks)))
            db.execute(delete(models.SimSession).where(models.SimSession.id.in_(session_pks)))

        pkgs = list(db.scalars(select(models.ModelPackage).where(models.ModelPackage.study_pk.in_(study_pks))))
        pkg_pks = [pk.id for pk in pkgs]
        models_removed = len(pkg_pks)
        if pkg_pks:
            db.execute(delete(models.Stone).where(models.Stone.model_pk.in_(pkg_pks)))
            db.execute(delete(models.ModelPackage).where(models.ModelPackage.id.in_(pkg_pks)))

        db.execute(delete(models.ProcessingJob).where(models.ProcessingJob.study_pk.in_(study_pks)))
        db.execute(delete(models.Study).where(models.Study.id.in_(study_pks)))

    db.execute(delete(models.PatientProfile).where(models.PatientProfile.patient_pk == p.id))
    db.delete(p)
    db.commit()

    dirs_removed = 0
    for sid in study_ids:
        try:
            d = storage.study_dir(sid)
            if d.exists():
                shutil.rmtree(d, ignore_errors=True)
                dirs_removed += 1
        except Exception:
            pass

    return {
        "deleted": True,
        "patient_id": patient_id,
        "studies_removed": study_ids,
        "models_removed": models_removed,
        "sessions_removed": sessions_removed,
        "reports_removed": reports_removed,
        "dirs_removed": dirs_removed,
    }
