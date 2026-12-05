import os
from pathlib import Path

DATABASE_URL = os.getenv("DATABASE_URL", "sqlite:///./surgitwin.db")  # prod: postgresql+psycopg://user:pw@host/surgitwin
STORAGE_ROOT = Path(os.getenv("STORAGE_ROOT", "./data/studies")).resolve()
MAX_UPLOAD_MB = int(os.getenv("MAX_UPLOAD_MB", "4096"))          # compressed upload cap
MAX_UNZIPPED_MB = int(os.getenv("MAX_UNZIPPED_MB", "8192"))       # zip-bomb guard
# "key1:admin,key2:doctor,key3:service". Unset => DEV MODE (auth off, everyone is admin).
API_KEYS = {k: r for k, r in (p.split(":", 1) for p in os.getenv("API_KEYS", "").split(",") if ":" in p)}
REQUIRE_AUTH = os.getenv("REQUIRE_AUTH", "0") == "1"
ADMIN_USERNAME, ADMIN_PASSWORD = os.getenv("ADMIN_USERNAME"), os.getenv("ADMIN_PASSWORD")  # bootstrap first admin
DEV_MODE = not API_KEYS and not REQUIRE_AUTH

# Automatic 3D model step (runs after CT processing). Never taken from API callers (a path there would be a file-read hole).
AUTO_MODEL = os.getenv("AUTO_MODEL", "1") == "1"
SEGMENTATION_METHOD = os.getenv("SEGMENTATION_METHOD", "totalsegmentator")   # or folder:<dir> for tests
SEGMENTATION_DEVICE = os.getenv("SEGMENTATION_DEVICE", "gpu")                # gpu | cpu
SEGMENTATION_FAST = os.getenv("SEGMENTATION_FAST", "1") == "1"               # fast = 3 mm model, fits a 4 GB GPU
TOTALSEG_EXE = os.getenv("SURGITWIN_TOTALSEG") or None
