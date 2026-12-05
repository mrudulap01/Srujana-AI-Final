#!/usr/bin/env python3
"""Thin CLI wrapper. Usage: python tools/validate_ct_input.py <folder>"""
import os, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from surgitwin_recon.ct_validation import validate  # noqa: E402

if __name__ == "__main__":
    folder = sys.argv[1] if len(sys.argv) > 1 else "test_data/synthetic_case_001"
    probs, warns = validate(folder)
    for w in warns: print("WARN :", w)
    for p in probs: print("FAIL :", p)
    print("RESULT:", "PASS" if not probs else "FAIL")
    sys.exit(1 if probs else 0)
