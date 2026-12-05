#!/usr/bin/env python3
"""
Download TotalSegmentator's small public test CT (a REAL abdominal CT, 3 mm, non-contrast) and, optionally, run
TotalSegmentator on it. Used for the real-data evidence tests. The file is NOT redistributed in this repository.

  python tools/fetch_real_sample.py [--run-totalseg]

Creates test_data/real_sample/{example_ct_sm.nii.gz, example_seg_fast_UPSTREAM.nii.gz, processed/, ts_out/}.
Source: https://github.com/wasserth/TotalSegmentator (tests/reference_files). Check that repository's licence before reuse.
"""
import argparse, os, subprocess, sys, urllib.request
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
D = os.path.join(ROOT, "test_data", "real_sample")
BASE = "https://raw.githubusercontent.com/wasserth/TotalSegmentator/master/tests/reference_files/"
os.makedirs(D, exist_ok=True)
for src, dst in (("example_ct_sm.nii.gz", "example_ct_sm.nii.gz"), ("example_seg_fast.nii.gz", "example_seg_fast_UPSTREAM.nii.gz")):
    p = os.path.join(D, dst)
    if not os.path.exists(p):
        urllib.request.urlretrieve(BASE + src, p); print("downloaded", dst)
subprocess.check_call([sys.executable, os.path.join(ROOT, "tools", "nifti_to_processed.py"), "--in", os.path.join(D, "example_ct_sm.nii.gz"),
                       "--out", os.path.join(D, "processed"), "--patient-id", "ST-REAL-001", "--study-id", "STUDY-TS-EXAMPLE",
                       "--note", "TotalSegmentator repo test CT, downsampled to 3 mm"])
if "--run-totalseg" in sys.argv:
    subprocess.check_call([sys.executable, os.path.join(ROOT, "tools", "segment_kidneys.py"), "--ct", os.path.join(D, "example_ct_sm.nii.gz"),
                           "--out", os.path.join(D, "ts_out"), "--fast"])
