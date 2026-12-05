"""Managed file storage. Large CT/model files live on disk; the API only returns metadata + download URLs."""
import re
import zipfile
from pathlib import Path

from fastapi import HTTPException, UploadFile

from . import config

ID_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")


def safe_id(value: str, what: str = "id") -> str:
    if not ID_RE.match(value or ""):
        raise HTTPException(422, f"invalid {what}: use letters, digits, '_' or '-' (max 64)")
    return value


def study_dir(study_id: str) -> Path:
    p = (config.STORAGE_ROOT / safe_id(study_id, "study_id")).resolve()
    if config.STORAGE_ROOT not in p.parents:
        raise HTTPException(400, "path escapes storage root")
    return p


def resolve_inside(base: Path, rel: str) -> Path:
    p = (base / rel).resolve()
    if base.resolve() not in p.parents and p != base.resolve():
        raise HTTPException(400, "path escapes storage root")
    return p


async def save_upload(file: UploadFile, dest: Path) -> int:
    """Stream to disk in chunks, enforcing MAX_UPLOAD_MB. Returns bytes written."""
    dest.parent.mkdir(parents=True, exist_ok=True)
    limit, total = config.MAX_UPLOAD_MB * 1024 * 1024, 0
    with open(dest, "wb") as f:
        while chunk := await file.read(1024 * 1024):
            total += len(chunk)
            if total > limit:
                f.close()
                dest.unlink(missing_ok=True)
                raise HTTPException(413, f"upload exceeds {config.MAX_UPLOAD_MB} MB")
            f.write(chunk)
    return total


def safe_extract_zip(zip_path: Path, dest: Path) -> int:
    """Extract with zip-slip and zip-bomb protection. Returns number of files."""
    dest.mkdir(parents=True, exist_ok=True)
    try:
        zf = zipfile.ZipFile(zip_path)
    except zipfile.BadZipFile:
        raise HTTPException(400, "not a valid zip file")
    with zf:
        total = sum(i.file_size for i in zf.infolist())
        if total > config.MAX_UNZIPPED_MB * 1024 * 1024:
            raise HTTPException(413, "zip expands beyond the allowed size")
        n = 0
        for info in zf.infolist():
            if info.is_dir():
                continue
            target = (dest / info.filename).resolve()
            if dest.resolve() not in target.parents:
                raise HTTPException(400, f"unsafe path in zip: {info.filename}")
            target.parent.mkdir(parents=True, exist_ok=True)
            with zf.open(info) as src, open(target, "wb") as out:
                while chunk := src.read(1024 * 1024):
                    out.write(chunk)
            n += 1
    return n
