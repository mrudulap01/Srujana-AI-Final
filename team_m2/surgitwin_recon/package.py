"""build_package: CT case -> upload-ready patient_model.zip for POST /api/models.

Upload rules (from Member 1): the zip must contain metadata.json and BARE .glb file names (all at the
zip root, no folders), and the patient_id / study_id inside metadata.json must match the study.
Default ("strict") zip = metadata.json + *.glb ONLY, because it is not known whether the endpoint
tolerates extra files. include_centerlines=True also adds centerlines.json (ask Member 1 first).
"""
import json
import os
import shutil
import tempfile
import zipfile

from . import pipeline


def build_package(case_dir, out_zip, kidney_mask_dir=None, patient_id=None, study_id=None,
                  include_centerlines=False, force_synthetic=None, gt_dir=None, with_collision=False, **kw):
    if not include_centerlines:
        kw.pop("segment_urinary", None)          # strict zip carries no centerlines.json, so none may be referenced
    tmp = tempfile.mkdtemp(prefix="patient_model_")
    try:
        pipeline.run(case_dir, tmp, kidney_mask_dir, generic_centerlines=include_centerlines,
                     force_synthetic=force_synthetic, gt_dir=gt_dir, with_collision=with_collision, **kw)
        mpath = os.path.join(tmp, "metadata.json")
        meta = json.load(open(mpath))
        if patient_id:
            meta["patient_id"] = patient_id
        if study_id:
            meta["study_id"] = study_id
        json.dump(meta, open(mpath, "w"), indent=2)
        if include_centerlines:
            cpath = os.path.join(tmp, "centerlines.json")
            c = json.load(open(cpath))
            c["patient_id"], c["study_id"] = meta["patient_id"], meta["study_id"]
            json.dump(c, open(cpath, "w"), indent=1)
        names = ["metadata.json"] + sorted(s["file"] for s in meta["structures"])
        if with_collision:
            names += sorted(s["mesh_stats"]["collision"]["file"] for s in meta["structures"])
        if include_centerlines:
            names.append("centerlines.json")
        os.makedirs(os.path.dirname(os.path.abspath(out_zip)), exist_ok=True)
        with zipfile.ZipFile(out_zip, "w", zipfile.ZIP_DEFLATED) as z:
            for n in names:
                assert "/" not in n and "\\" not in n, f"non-bare name {n}"
                z.write(os.path.join(tmp, n), arcname=n)
        return meta
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
