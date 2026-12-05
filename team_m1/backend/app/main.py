"""SurgiTwin backend. Run:  uvicorn backend.app.main:app --reload   (from the repo root)"""
from contextlib import asynccontextmanager

from fastapi import FastAPI, Request

from . import config, security
from .database import SessionLocal, init_db
from .models import AuditLog
from .routers import auth, models_api, patients, processing, reports, sessions, studies


@asynccontextmanager
async def lifespan(app: FastAPI):
    config.STORAGE_ROOT.mkdir(parents=True, exist_ok=True)
    init_db()
    if config.ADMIN_USERNAME and config.ADMIN_PASSWORD:     # bootstrap the first admin once
        from sqlalchemy import select
        from . import auth_utils
        from .models import User
        with SessionLocal() as db:
            if not db.scalar(select(User).limit(1)):
                db.add(User(username=config.ADMIN_USERNAME, role="admin",
                            password_hash=auth_utils.hash_password(config.ADMIN_PASSWORD)))
                db.commit()
    yield


app = FastAPI(title="SurgiTwin API", version="1.0.0-rc1", lifespan=lifespan,
              description="Patient/study registry, CT processing jobs, model packages, simulation sessions, reports. "
                          "Research prototype - not for clinical use.")


@app.middleware("http")
async def audit(request: Request, call_next):
    response = await call_next(request)
    if request.url.path.startswith("/api"):          # SRS 6.3: access and modification events are audited
        try:
            key = request.headers.get("x-api-key")
            role = "admin" if config.DEV_MODE else config.API_KEYS.get(key or "", "anonymous")
            actor = "dev" if config.DEV_MODE else ("key:" + __import__("hashlib").sha256((key or "").encode()).hexdigest()[:8])
            with SessionLocal() as db:
                db.add(AuditLog(actor=actor, role=role, method=request.method, path=request.url.path[:255],
                                status_code=response.status_code))
                db.commit()
        except Exception:
            pass  # auditing must never break the request
    return response


@app.get("/api/health")
def health():
    return {"status": "ok", "auth": "DEV MODE (no auth)" if config.DEV_MODE else "api-key",
            "storage_root": str(config.STORAGE_ROOT)}


for r in (auth.router, patients.router, studies.router, processing.router, models_api.router, sessions.router, reports.router):
    app.include_router(r)
