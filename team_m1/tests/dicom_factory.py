"""Writes fake-but-valid CT DICOM files from (headers, arrays) made by test_series_assembly.make_series.
Needs pydicom. NOTE: written against pydicom 2.x/3.x APIs; not executed in the authoring sandbox."""
import os

import numpy as np


def write_series(folder, headers, arrays, study_date="20261020", description="Abdomen Non-Contrast"):
    from pydicom.dataset import FileDataset, FileMetaDataset
    from pydicom.uid import ExplicitVRLittleEndian, generate_uid
    os.makedirs(folder, exist_ok=True)
    study_uid = generate_uid()
    paths = []
    for n, (h, arr) in enumerate(zip(headers, arrays)):
        sop = generate_uid()
        meta = FileMetaDataset()
        meta.MediaStorageSOPClassUID = "1.2.840.10008.5.1.4.1.1.2"
        meta.MediaStorageSOPInstanceUID = sop
        meta.TransferSyntaxUID = ExplicitVRLittleEndian
        path = os.path.join(folder, f"IM{n:04d}.dcm")
        ds = FileDataset(path, {}, file_meta=meta, preamble=b"\0" * 128)
        ds.SOPClassUID, ds.SOPInstanceUID = meta.MediaStorageSOPClassUID, sop
        ds.Modality, ds.SeriesInstanceUID, ds.StudyInstanceUID = "CT", h.SeriesInstanceUID, study_uid
        ds.FrameOfReferenceUID = h.FrameOfReferenceUID
        ds.StudyDate, ds.SeriesDescription = study_date, description
        ds.PatientName, ds.PatientID = "", "ANON"
        ds.Rows, ds.Columns = int(h.Rows), int(h.Columns)
        ds.ImagePositionPatient = [float(x) for x in h.ImagePositionPatient]
        ds.ImageOrientationPatient = [float(x) for x in h.ImageOrientationPatient]
        ds.PixelSpacing = [float(x) for x in h.PixelSpacing]
        ds.SliceThickness = float(h.SliceThickness)
        ds.RescaleSlope, ds.RescaleIntercept = "1", "-1024"
        ds.InstanceNumber = n + 1   # shuffled on purpose: must NOT drive ordering
        ds.SamplesPerPixel, ds.PhotometricInterpretation = 1, "MONOCHROME2"
        ds.BitsAllocated = ds.BitsStored = 16
        ds.HighBit, ds.PixelRepresentation = 15, 0
        ds.PixelData = np.ascontiguousarray(arr, dtype="<u2").tobytes()
        try:
            ds.save_as(path, enforce_file_format=True)       # pydicom >= 3
        except TypeError:
            ds.save_as(path, write_like_original=False)      # pydicom 2.x
        paths.append(path)
    return paths
