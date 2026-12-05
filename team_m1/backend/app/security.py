"""Prototype access control: API key -> role. NOT production auth (no user accounts, no TLS here).
Roles: admin (everything), doctor (read patients/models, run sessions, reports), service (pipeline & simulator).
TLS must be terminated by the deployment (reverse proxy) - SRS 6.3 'secure transport'."""
import hashlib

from fastapi import Depends, Header, HTTPException

from . import config

ROLES = ("admin", "doctor", "service")


class Principal:
    def __init__(self, actor: str, role: str):
        self.actor, self.role = actor, role


def current_principal(x_api_key: str | None = Header(default=None),
                      authorization: str | None = Header(default=None)) -> Principal:
    if config.DEV_MODE:
        return Principal("dev", "admin")
    if authorization and authorization.lower().startswith("bearer "):
        from . import auth_utils
        claims = auth_utils.decode_token(authorization[7:].strip())
        if claims and claims.get("role") in ROLES:
            return Principal(str(claims["sub"]), claims["role"])
        raise HTTPException(401, "invalid or expired token")
    role = config.API_KEYS.get(x_api_key or "")
    if role not in ROLES:
        raise HTTPException(401, "missing or invalid X-API-Key")
    return Principal("key:" + hashlib.sha256(x_api_key.encode()).hexdigest()[:8], role)  # never log the key


def require(*roles: str):
    def dep(p: Principal = Depends(current_principal)) -> Principal:
        if p.role != "admin" and p.role not in roles:
            raise HTTPException(403, f"role '{p.role}' may not do this")
        return p
    return dep
