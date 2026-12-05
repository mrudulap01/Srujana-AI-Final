"""Create a synthetic DICOM CT series (asymmetric phantom: big 'stone' on patient RIGHT) for first-run testing.
  python scripts/make_synthetic_dicom.py sample_dicom [--tilt 15]      (needs pydicom)"""
import argparse, os, sys
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from tests.dicom_factory import write_series
from tests.test_series_assembly import make_series

ap = argparse.ArgumentParser(); ap.add_argument("out"); ap.add_argument("--tilt", type=float, default=0.0)
a = ap.parse_args()
h, arr = make_series(n=60 if a.tilt else 40, tilt_deg=a.tilt)
paths = write_series(a.out, h, arr)
print(f"wrote {len(paths)} synthetic DICOM slices to {a.out}")
