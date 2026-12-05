#!/usr/bin/env python3
"""Dependency-free (gzip + struct + NumPy) Contract-1 header check for a .nii/.nii.gz.
Useful where nibabel is unavailable. Usage: python tools/check_nifti_header.py path/to/ct_volume.nii.gz"""
import gzip
import struct
import sys

import numpy as np

sys.path.insert(0, __file__.rsplit("/tools/", 1)[0])
from surgitwin_ct.geometry import axcodes  # noqa: E402

DT = {2: "<u1", 4: "<i2", 8: "<i4", 16: "<f4", 64: "<f8", 512: "<u2"}


def read(path):
    raw = (gzip.open if path.endswith(".gz") else open)(path, "rb").read()
    h = raw[:348]
    if struct.unpack("<i", h[:4])[0] != 348:
        raise ValueError("not little-endian NIfTI-1")
    dim = struct.unpack("<8h", h[40:56])
    dtype = DT[struct.unpack("<h", h[70:72])[0]]
    pixdim = struct.unpack("<8f", h[76:108])
    off = int(struct.unpack("<f", h[108:112])[0])
    qc, sc = struct.unpack("<2h", h[252:256])
    sform = np.array([struct.unpack("<4f", h[280 + 16 * i:296 + 16 * i]) for i in range(3)] + [(0, 0, 0, 1)])
    b, c, d = struct.unpack("<3f", h[256:268])
    qo = struct.unpack("<3f", h[268:280])
    a = np.sqrt(max(0.0, 1 - b * b - c * c - d * d))
    R = np.array([[a*a+b*b-c*c-d*d, 2*(b*c-a*d), 2*(b*d+a*c)], [2*(b*c+a*d), a*a+c*c-b*b-d*d, 2*(c*d-a*b)],
                  [2*(b*d-a*c), 2*(c*d+a*b), a*a+d*d-c*c-b*b]])
    q = np.eye(4); qfac = pixdim[0] if pixdim[0] in (-1.0, 1.0) else 1.0
    q[:3, :3] = R * np.array([pixdim[1], pixdim[2], pixdim[3] * qfac]); q[:3, 3] = qo
    n = int(np.prod(dim[1:4]))
    data = np.frombuffer(raw[off:off + n * np.dtype(dtype).itemsize], dtype=dtype).reshape(dim[1:4], order="F")
    return dict(dim=dim[1:4], dtype=dtype, zooms=pixdim[1:4], qcode=qc, scode=sc, sform=sform, qform=q, data=data)


def check(path):
    p, w = [], []
    n = read(path)
    if n["scode"] != 1 or n["qcode"] != 1: p.append(f"sform/qform codes are {n['scode']}/{n['qcode']}, expected 1/1")
    if not np.allclose(n["sform"], n["qform"], atol=1e-3): p.append("sform and qform disagree")
    if axcodes(n["sform"]) != ("R", "A", "S"): p.append(f"orientation {axcodes(n['sform'])}")
    if np.any(np.array(n["zooms"]) <= 0) or np.any(np.array(n["zooms"]) >= 10): p.append("implausible spacing")
    d = n["data"].astype(np.float64)
    if not np.isfinite(d).all(): p.append("NaN/Inf")
    if d.min() > -500: p.append(f"min HU {d.min()} (air expected)")
    if d.max() < 300: w.append(f"max HU {d.max()}")
    return n, p, w


if __name__ == "__main__":
    n, p, w = check(sys.argv[1])
    print("shape", n["dim"], "dtype", n["dtype"], "spacing", [round(float(z), 4) for z in n["zooms"]],
          "HU", float(n["data"].min()), float(n["data"].max()))
    for x in w: print("WARN :", x)
    for x in p: print("FAIL :", x)
    print("RESULT:", "PASS" if not p else "FAIL")
    sys.exit(1 if p else 0)
