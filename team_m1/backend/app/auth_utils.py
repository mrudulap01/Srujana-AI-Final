"""Password hashing (scrypt, stdlib), JWT tokens (PyJWT), login lockout. Pure - no web framework needed."""
from __future__ import annotations

import base64
import hashlib
import hmac
import os
import secrets
import time

MIN_PASSWORD_LEN = 10
SCRYPT = dict(n=2 ** 14, r=8, p=1, dklen=32)
TOKEN_TTL_S = int(os.getenv("TOKEN_TTL_S", "28800"))  # 8 h
_SECRET = os.getenv("SURGITWIN_SECRET") or secrets.token_hex(32)  # unset => tokens die on restart (fine for dev)


def hash_password(password: str) -> str:
    if len(password) < MIN_PASSWORD_LEN:
        raise ValueError(f"password must be at least {MIN_PASSWORD_LEN} characters")
    salt = os.urandom(16)
    dk = hashlib.scrypt(password.encode(), salt=salt, **SCRYPT)
    return "scrypt$" + base64.b64encode(salt).decode() + "$" + base64.b64encode(dk).decode()


def verify_password(password: str, stored: str) -> bool:
    try:
        scheme, salt_b, dk_b = stored.split("$")
        if scheme != "scrypt":
            return False
        dk = hashlib.scrypt(password.encode(), salt=base64.b64decode(salt_b), **SCRYPT)
        return hmac.compare_digest(dk, base64.b64decode(dk_b))
    except Exception:
        return False


def make_token(username: str, role: str, now: float | None = None) -> str:
    import jwt
    t = int(now or time.time())
    return jwt.encode({"sub": username, "role": role, "iat": t, "exp": t + TOKEN_TTL_S}, _SECRET, algorithm="HS256")


def decode_token(token: str) -> dict | None:
    import jwt
    try:
        return jwt.decode(token, _SECRET, algorithms=["HS256"])   # algorithms pinned: no 'none' downgrade
    except jwt.PyJWTError:
        return None


class LoginLimiter:
    """Lock a username for `lock_s` after `max_fail` consecutive failures (in-memory, single process)."""
    def __init__(self, max_fail: int = 5, lock_s: int = 300):
        self.max_fail, self.lock_s, self._f = max_fail, lock_s, {}

    def blocked(self, user: str, now: float | None = None) -> bool:
        n, until = self._f.get(user, (0, 0.0))
        return until > (now or time.time())

    def fail(self, user: str, now: float | None = None):
        n, _ = self._f.get(user, (0, 0.0))
        n += 1
        self._f[user] = (n, (now or time.time()) + self.lock_s if n >= self.max_fail else 0.0)

    def ok(self, user: str):
        self._f.pop(user, None)
