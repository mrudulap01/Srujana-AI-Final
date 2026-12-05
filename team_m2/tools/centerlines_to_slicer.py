#!/usr/bin/env python3
"""
Export centerlines.json to Slicer curve files so they can be loaded over the CT in 3D Slicer to
CHECK alignment (and edited, then re-imported with build_centerlines.py).

  python tools/centerlines_to_slicer.py patient_model_TEST/centerlines.json --out slicer_curves/

Load the CT (NIfTI) first, then drag the .mrk.json files in. No transforms on the volume.
UNTESTED inside Slicer (written without access to it).
"""
import argparse, json, os, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
import numpy as np  # noqa: E402
from surgitwin_recon import export, slicer_import  # noqa: E402

ap = argparse.ArgumentParser()
ap.add_argument("centerlines")
ap.add_argument("--out", default="slicer_curves")
a = ap.parse_args()
doc = json.load(open(a.centerlines))
os.makedirs(a.out, exist_ok=True)
for s in doc["sides"].values():
    for p in [s["ureter"]] + s["calyces"]:
        ras = export.glb_m_to_ras_mm(np.array(p["points_m"]))
        slicer_import.write_slicer_curve(ras, os.path.join(a.out, f"{p['id']}.mrk.json"), name=p["id"])
        print("wrote", p["id"])
