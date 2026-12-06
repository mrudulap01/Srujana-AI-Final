"""POST /api/process runs surgitwin_ct.pipeline in a background task (SRS NFR-004: asynchronous processing)."""
import datetime as dt
import sys
import uuid
from pathlib import Path

from fastapi import APIRouter, BackgroundTasks, Depends, HTTPException
from sqlalchemy import select
from sqlalchemy.orm import Session

from .. import config, models, schemas, storage
from ..database import SessionLocal, get_db
from ..security import require
from .studies import get_study

_REPO = Path(__file__).resolve().parents[3]                    # team_m1/
for _p in (_REPO, _REPO.parent / "team_m2", _REPO.parent / "team_auto", _REPO.parent / "m2", _REPO.parent / "auto"):  # surgitwin_ct, surgitwin_recon, surgitwin_auto
    if _p.is_dir() and str(_p) not in sys.path:
        sys.path.insert(0, str(_p))
router = APIRouter(prefix="/api/process", tags=["processing"])


def job_out(j: models.ProcessingJob, study_id: str) -> schemas.JobOut:
    return schemas.JobOut(job_id=j.job_id, study_id=study_id, status=j.status, error_code=j.error_code,
                          message=j.message, created_utc=j.created_utc, finished_utc=j.finished_utc, result=j.result)


def run_job(job_id: str) -> None:
    """Background worker. Opens its own DB session (the request's session is closed by then)."""
    from surgitwin_ct.pipeline import process_study
    db = SessionLocal()
    try:
        job = db.scalar(select(models.ProcessingJob).where(models.ProcessingJob.job_id == job_id))
        study = db.get(models.Study, job.study_pk)
        patient = db.get(models.Patient, study.patient_pk)
        job.status, study.status = "running", "processing"
        db.commit()

        def on_status(state, msg):
            study.status, study.status_message = state, msg
            db.commit()

        base = storage.study_dir(study.study_id)
        opts = job.options or {}
        res = process_study(str(base / "incoming"), str(base), patient.patient_id, study.study_id,
                            series_uid=opts.get("series_uid"), isotropic_mm=opts.get("isotropic_mm"),
                            make_denoised=bool(opts.get("make_denoised")), on_status=on_status)
        job.status, job.error_code, job.message = res["status"], res.get("error_code"), res.get("message")
        job.result, job.finished_utc = res, dt.datetime.now(dt.timezone.utc)
        study.status = res["status"]
        study.status_message = res.get("message") or "processed"
        if res["status"] == "processed":
            study.series_uid = res.get("series_uid")
            try:
                import json
                meta = json.loads((base / "processed" / "ct_metadata.json").read_text())
                study.contrast_phase = meta.get("scan", {}).get("contrast_phase")
                if meta.get("scan", {}).get("date") and not study.scan_date:
                    study.scan_date = dt.date.fromisoformat(meta["scan"]["date"])
            except Exception:
                pass
            study.ct_file_reference = f"{study.study_id}/processed/"
        db.commit()
        if res["status"] == "processed" and config.AUTO_MODEL and opts.get("auto_model", True):
            _build_model(db, job, study, patient, base, opts, on_status)
    except Exception as e:  # never leave a job stuck in 'running'
        db.rollback()
        job = db.scalar(select(models.ProcessingJob).where(models.ProcessingJob.job_id == job_id))
        if job:
            job.status, job.error_code, job.message = "failed", "worker_crash", f"{type(e).__name__}: {e}"
            job.finished_utc = dt.datetime.now(dt.timezone.utc)
            st = db.get(models.Study, job.study_pk)
            st.status, st.status_message = "failed", job.message
            db.commit()
    finally:
        db.close()


def _build_model(db, job, study, patient, base, opts, on_status):
    """Segment kidneys -> stones -> meshes -> validate -> register, so Unity can load it. Failure leaves CT results intact."""
    from surgitwin_auto.auto import build_model
    from .models_api import install_package, validate_package
    study.model_status = "building"
    db.commit()
    r = build_model(str(base), method=config.SEGMENTATION_METHOD, fast=config.SEGMENTATION_FAST,
                    device=config.SEGMENTATION_DEVICE, kidney_scale=float(opts.get("kidney_scale", 1.0)),
                    on_status=on_status, totalseg_exe=config.TOTALSEG_EXE)
    job.result = {**(job.result or {}), "model": {k: v for k, v in r.items() if k != "package_dir"}}
    if r["status"] != "modelled":
        job.status, job.error_code, job.message = "model_failed", r["status"], r.get("message")
        study.status, study.model_status, study.status_message = "model_failed", "failed", r.get("message")
        db.commit()
        return
    meta = validate_package(Path(r["package_dir"]), study, patient.patient_id)
    install_package(db, study, Path(r["package_dir"]), meta, move=False)
    job.status, study.status, study.status_message = "modelled", "modelled", "3D model ready"
    db.commit()


@router.post("", response_model=schemas.JobOut, status_code=202, dependencies=[Depends(require("service"))])
def start_processing(body: schemas.ProcessRequest, bg: BackgroundTasks, db: Session = Depends(get_db)):
    s = get_study(db, body.study_id)
    if s.status in ("processing", "validating"):
        raise HTTPException(409, "study is already being processed")
    if not (storage.study_dir(s.study_id) / "incoming").is_dir():
        raise HTTPException(409, "no DICOM data uploaded for this study (POST /api/studies/{id}/upload first)")
    job = models.ProcessingJob(job_id="JOB-" + uuid.uuid4().hex[:10].upper(), study_pk=s.id, status="queued",
                               options=body.model_dump(exclude={"study_id"}))
    s.status, s.status_message = "validating", "queued"
    db.add(job)
    db.commit()
    bg.add_task(run_job, job.job_id)
    return job_out(job, s.study_id)


@router.get("/{job_id}", response_model=schemas.JobOut, dependencies=[Depends(require("doctor", "service"))])
def job_status(job_id: str, db: Session = Depends(get_db)):
    j = db.scalar(select(models.ProcessingJob).where(models.ProcessingJob.job_id == job_id))
    if not j:
        raise HTTPException(404, "job not found")
    return job_out(j, db.get(models.Study, j.study_pk).study_id)
