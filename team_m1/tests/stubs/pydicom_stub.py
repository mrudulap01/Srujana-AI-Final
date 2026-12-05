"""Tiny stand-in for pydicom so pipeline FLOW can be tested where pydicom cannot be installed.
'DICOM' files here are pickles; anything else raises on read, like a non-DICOM file would."""
import pickle
import types

import numpy as np


def write_fake(path, header: dict, pixels: np.ndarray):
    with open(path, "wb") as f:
        pickle.dump({"hdr": header, "pixels": pixels}, f)


def dcmread(path, stop_before_pixels=False, force=False):
    with open(path, "rb") as f:
        d = pickle.load(f)                      # raises for text/garbage files -> "not DICOM"
    ds = types.SimpleNamespace(**d["hdr"])
    if not stop_before_pixels:
        ds.pixel_array = d["pixels"]
    return ds
