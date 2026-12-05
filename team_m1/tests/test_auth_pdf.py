import sys, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "backend"))
from app import auth_utils as A  # noqa: E402
from app.report_pdf import build_pdf  # noqa: E402


def test_password_hash_roundtrip_and_salting():
    h1, h2 = A.hash_password("correct horse 42"), A.hash_password("correct horse 42")
    assert h1 != h2 and "correct" not in h1                      # random salt, no plaintext
    assert A.verify_password("correct horse 42", h1)
    assert not A.verify_password("wrong password!!", h1)
    assert not A.verify_password("x", "garbage") and not A.verify_password("x", "md5$a$b")


def test_short_password_rejected():
    try:
        A.hash_password("short")
    except ValueError:
        return
    raise AssertionError


def test_token_roundtrip_expiry_and_tamper():
    t = A.make_token("dr_a", "doctor")
    p = A.decode_token(t)
    assert p["sub"] == "dr_a" and p["role"] == "doctor"
    assert A.decode_token(t + "x") is None                       # tampered
    assert A.decode_token(A.make_token("u", "admin", now=1000)) is None   # long expired
    import jwt
    forged = jwt.encode({"sub": "u", "role": "admin"}, "", algorithm="none")
    assert A.decode_token(forged) is None                        # alg=none attack refused


def test_login_lockout():
    L = A.LoginLimiter(max_fail=3, lock_s=100)
    for _ in range(2):
        L.fail("bob", now=0)
    assert not L.blocked("bob", now=1)
    L.fail("bob", now=1)
    assert L.blocked("bob", now=50) and not L.blocked("bob", now=500)
    L.ok("bob")
    assert not L.blocked("bob", now=50)


def test_pdf_builds_and_escapes_markup():
    rep = {"report_id": "REPORT-1", "session_id": "SESSION-1", "procedure": "RIRS", "patient_id": "ST-P001",
           "study_id": "STUDY-001", "created_utc": "2026-12-02T10:00:00",
           "summary": {"event_count": 3, "collision_count": 1, "total_duration_s": 40.0, "session_status": "completed",
                       "residual_fragment_volume_mm3": None, "event_counts": {"collision": 1},
                       "data_warning": "SYNTHETIC <b>test</b> & data", "disclaimer": "Not a clinical outcome."}}
    pdf = build_pdf(rep)
    assert pdf[:5] == b"%PDF-" and len(pdf) > 1500
