"""Turn a NIfTI CT (RAS+, axis-aligned, HU) into a DICOM series, so the full DICOM->model chain can be tested.
  python make_dicom_from_nifti.py ../m2/test_data/synthetic_case_001/ct_volume.nii.gz sample_dicom"""
import os, sys
from types import SimpleNamespace as NS
import nibabel as nib, numpy as np
HERE = os.path.dirname(os.path.abspath(__file__))
for _sub in ("team_m1", "m1"):
    _p = os.path.join(os.path.dirname(HERE), _sub)
    if os.path.isdir(_p):
        sys.path.insert(0, _p)
        break
from tests.dicom_factory import write_series

img = nib.load(sys.argv[1]); ct = np.asanyarray(img.dataobj).astype(np.int32); A = img.affine
nx, ny, nz = ct.shape; sx, sy, sz = np.abs(np.diag(A)[:3])
heads, arrs = [], []
for k in range(nz):
    xr = A[0, 3] + sx * (nx - 1); yr = A[1, 3] + sy * (ny - 1); zr = A[2, 3] + sz * k
    ipp = [-xr, -yr, zr]                                    # LPS position of pixel (row 0, col 0)
    arrs.append(np.clip(ct[::-1, ::-1, k].T + 1024, 0, 65535).astype(np.uint16))   # [row, col]
    heads.append(NS(Modality="CT", SeriesInstanceUID="1.2.3.4", FrameOfReferenceUID="9.9", Rows=ny, Columns=nx,
                    ImagePositionPatient=ipp, ImageOrientationPatient=[1, 0, 0, 0, 1, 0], PixelSpacing=[sy, sx],
                    SliceThickness=sz, RescaleSlope=1.0, RescaleIntercept=-1024.0, SOPInstanceUID=f"1.2.{k}",
                    PatientName="", PatientBirthDate=""))
print(len(write_series(sys.argv[2], heads, arrs)), "slices written")
