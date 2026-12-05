#!/usr/bin/env python3
"""Verify the Member 2 AI environment: imports, versions, a real tensor op, a MONAI forward pass, TotalSegmentator weights.
  python env/check_env.py            (exit code 1 if a REQUIRED component is missing)
"""
import glob, importlib, os, sys

REQUIRED = ["numpy", "scipy", "skimage", "nibabel", "trimesh", "pyvista", "vtk", "jsonschema", "networkx"]
AI = ["torch", "monai", "totalsegmentator", "nnunetv2", "SimpleITK"]
bad = []
print(f"python {sys.version.split()[0]}")
for name, req in [(n, True) for n in REQUIRED] + [(n, False) for n in AI]:
    try:
        m = importlib.import_module(name); print(f"  OK   {name:18s} {getattr(m, '__version__', '')}")
    except Exception as e:
        print(f"  {'MISSING' if req else 'absent '} {name:18s} {type(e).__name__}: {str(e)[:70]}")
        if req: bad.append(name)
try:
    import torch, monai
    dev = "cuda" if torch.cuda.is_available() else "cpu"
    print(f"\ntorch device available: {dev}" + ("" if dev == "cuda" else "  (CPU only: fine for the toy tests, slow for real training)"))
    from monai.networks.nets import UNet
    net = UNet(spatial_dims=3, in_channels=1, out_channels=2, channels=(4, 8), strides=(2,), num_res_units=1)
    y = net(torch.zeros(1, 1, 16, 16, 16)); assert tuple(y.shape) == (1, 2, 16, 16, 16)
    print("MONAI 3D U-Net forward pass: OK", tuple(y.shape))
except Exception as e:
    print("\nPyTorch/MONAI check FAILED:", type(e).__name__, e)
w = glob.glob(os.path.expanduser("~/.totalsegmentator/nnunet/results/*/*/fold_0/checkpoint_final.pth"))
print(f"TotalSegmentator weights cached: {len(w)} model(s)" + ("" if w else "  (downloaded on first run, needs internet; ~150-300 MB per model)"))
print("\nRESULT:", "OK" if not bad else f"MISSING REQUIRED: {bad}")
sys.exit(1 if bad else 0)
