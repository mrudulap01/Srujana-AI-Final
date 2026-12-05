from fastapi import APIRouter, Depends, HTTPException
from pydantic import BaseModel, ConfigDict, Field
from sqlalchemy import select
from sqlalchemy.orm import Session

from .. import auth_utils, models
from ..database import get_db
from ..security import Principal, current_principal, require

router = APIRouter(prefix="/api/auth", tags=["auth"])
_limiter = auth_utils.LoginLimiter()


class LoginIn(BaseModel):
    model_config = ConfigDict(extra="forbid")
    username: str = Field(min_length=1, max_length=64)
    password: str = Field(min_length=1, max_length=256)


class UserCreate(BaseModel):
    model_config = ConfigDict(extra="forbid")
    username: str = Field(pattern=r"^[A-Za-z0-9_.-]{3,64}$")
    password: str = Field(min_length=auth_utils.MIN_PASSWORD_LEN, max_length=256)
    role: str = Field(pattern="^(admin|doctor|service)$")


@router.post("/login")
def login(body: LoginIn, db: Session = Depends(get_db)):
    if _limiter.blocked(body.username):
        raise HTTPException(429, "too many failed attempts; try again later")
    u = db.scalar(select(models.User).where(models.User.username == body.username))
    # verify against a dummy hash when the user is unknown so timing does not reveal valid usernames
    ok = auth_utils.verify_password(body.password, u.password_hash if u else _DUMMY)
    if not (u and u.active and ok):
        _limiter.fail(body.username)
        raise HTTPException(401, "invalid username or password")
    _limiter.ok(body.username)
    return {"access_token": auth_utils.make_token(u.username, u.role), "token_type": "bearer",
            "role": u.role, "expires_in_s": auth_utils.TOKEN_TTL_S}


_DUMMY = auth_utils.hash_password("dummy-password-for-timing")


@router.post("/users", status_code=201, dependencies=[Depends(require())])  # admin only
def create_user(body: UserCreate, db: Session = Depends(get_db)):
    if db.scalar(select(models.User).where(models.User.username == body.username)):
        raise HTTPException(409, "username exists")
    db.add(models.User(username=body.username, password_hash=auth_utils.hash_password(body.password), role=body.role))
    db.commit()
    return {"username": body.username, "role": body.role}


@router.get("/me")
def me(p: Principal = Depends(current_principal)):
    return {"actor": p.actor, "role": p.role}
