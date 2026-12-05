"""Minimal NIfTI-1 writer/reader exposing the few nibabel calls export.py uses. Writes REAL NIfTI-1 bytes."""
import gzip
import struct

import numpy as np

from surgitwin_ct.geometry import axcodes as aff2axcodes  # noqa: F401
from tools.check_nifti_header import read as _read

_DT = {"int16": 4, "float32": 16, "uint8": 2, "int32": 8, "float64": 64, "uint16": 512}


class _Header(dict):
    def __init__(self):
        super().__init__(sform_code=0, qform_code=0)
        self.dtype, self.zooms = None, (1, 1, 1)

    def set_data_dtype(self, dt): self.dtype = np.dtype(dt)
    def set_xyzt_units(self, *_): pass
    def get_zooms(self): return tuple(self.zooms)


class Nifti1Image:
    def __init__(self, data, affine):
        self.dataobj = np.asarray(data)
        self.affine = np.asarray(affine, dtype=float)
        self.header = _Header()
        self.header.zooms = tuple(np.linalg.norm(self.affine[:3, :3], axis=0))
        self._q = self._s = None

    def set_qform(self, aff, code=1): self._q, self.header["qform_code"] = np.asarray(aff, float), int(code)
    def set_sform(self, aff, code=1): self._s, self.header["sform_code"] = np.asarray(aff, float), int(code)
    def get_qform(self): return self._q
    def get_sform(self): return self._s


def save(img, path):
    d = np.asarray(img.dataobj)
    dt = img.header.dtype or d.dtype
    d = d.astype(dt)
    h = bytearray(348)
    struct.pack_into("<i", h, 0, 348)
    struct.pack_into("<8h", h, 40, 3, *d.shape, 1, 1, 1, 1)
    struct.pack_into("<2h", h, 70, _DT[str(np.dtype(dt))], np.dtype(dt).itemsize * 8)
    z = img.header.get_zooms()
    struct.pack_into("<8f", h, 76, 1.0, *z, 0, 0, 0, 0)
    struct.pack_into("<f", h, 108, 352.0)
    struct.pack_into("<2f", h, 112, 1.0, 0.0)
    h[123] = 2  # mm
    struct.pack_into("<2h", h, 252, img.header["qform_code"], img.header["sform_code"])
    A = img._s
    struct.pack_into("<3f", h, 256, 0, 0, 0)            # quaternion b,c,d = identity rotation (axis-aligned RAS+)
    struct.pack_into("<3f", h, 268, *A[:3, 3])
    for i in range(3):
        struct.pack_into("<4f", h, 280 + 16 * i, *A[i])
    h[344:348] = b"n+1\0"
    raw = bytes(h) + b"\0\0\0\0" + np.asfortranarray(d).tobytes(order="F")
    with (gzip.open if str(path).endswith(".gz") else open)(path, "wb") as f:
        f.write(raw)


def load(path):
    n = _read(str(path))
    img = Nifti1Image(n["data"], n["sform"])
    img.set_sform(n["sform"], n["scode"]); img.set_qform(n["qform"], n["qcode"])
    img.header.zooms = tuple(float(x) for x in n["zooms"])
    return img


class affines:
    @staticmethod
    def apply_affine(aff, pts):
        pts = np.asarray(pts, float)
        return pts @ aff[:3, :3].T + aff[:3, 3]
