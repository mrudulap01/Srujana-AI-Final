#!/usr/bin/env python3
"""
Build centerlines.json from Slicer curves.

  python tools/build_centerlines.py spec.json --out centerlines.json

See surgitwin_recon/slicer_import.py (assemble) for the spec format and docs/04_centerlines_contract.md.
For generic PLACEHOLDER centerlines on a synthetic or no-lumen case use:
  python -m surgitwin_recon.pipeline --generic-centerlines ...
"""
import argparse, json, os, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from surgitwin_recon import centerline, slicer_import  # noqa: E402

ap = argparse.ArgumentParser()
ap.add_argument("spec")
ap.add_argument("--out", default="centerlines.json")
ap.add_argument("--spacing-mm", type=float, default=1.0)
a = ap.parse_args()
spec = json.load(open(a.spec))
doc, warnings = slicer_import.assemble(spec, base_dir=os.path.dirname(os.path.abspath(a.spec)), spacing_mm=a.spacing_mm)
json.dump(doc, open(a.out, "w"), indent=1)
for w in warnings:
    print("WARN:", w)
n = sum(1 + len(s["calyces"]) for s in doc["sides"].values())
print(f"Wrote {a.out}: {n} paths")
