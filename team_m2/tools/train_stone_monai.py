#!/usr/bin/env python3
"""
MONAI/PyTorch kidney-stone segmentation: training + evaluation script (Module 3, step 5).

TWO MODES
  1) --mode synthetic          trains a tiny 3D U-Net on randomly generated stone patches (smoke test: proves the
                               PyTorch/MONAI stack, loss, optimiser and Dice evaluation work end to end).
  2) --mode nifti              trains on real image/label pairs (e.g. the Zenodo 6042410 set after access is granted):
        python tools/train_stone_monai.py --mode nifti --images imgs/*.nii.gz --labels labs/*.nii.gz \
               --val-images v_imgs/*.nii.gz --val-labels v_labs/*.nii.gz --steps 3000 --device cuda --out run1
      Labels must be binary stone masks on the same grid as the image (1 = stone).

WHAT THIS IS NOT
  The default settings train a TOY network for a few dozen steps. It is NOT a usable stone model, the synthetic mode
  says nothing about real CT, and no weights are shipped. Real training needs real annotated data, a GPU, a patient-level
  train/validation/test split fixed in advance, and evaluation with evaluate.stone_level_metrics (per size band).

Intensity handling: HU is clipped to [-200, 1500] and scaled to [0, 1]. Do NOT use a soft-tissue window: stones live
at several hundred to >1000 HU and would be clipped away.
"""
import argparse, glob, json, os, sys, time
import numpy as np

HU_MIN, HU_MAX = -200.0, 1500.0


def scale(hu):
    return (np.clip(hu, HU_MIN, HU_MAX) - HU_MIN) / (HU_MAX - HU_MIN)


def synthetic_patch(rng, size=32):
    """Random HU patch: soft-tissue noise, a 'kidney' blob, 0-2 stones, and sometimes contrast-filled lumen as a confuser."""
    g = np.stack(np.meshgrid(*[np.arange(size)] * 3, indexing="ij")).astype(np.float32)
    hu = rng.normal(40, 10, (size,) * 3).astype(np.float32)
    c = size / 2 + rng.uniform(-3, 3, 3)
    hu[(((g - c[:, None, None, None]) / (size * 0.4)) ** 2).sum(0) < 1] = rng.normal(32, 8)
    lab = np.zeros((size,) * 3, np.float32)
    for _ in range(rng.integers(0, 3)):
        r = rng.uniform(1.5, 4.5); p = rng.uniform(8, size - 8, 3)
        m = ((g - p[:, None, None, None]) ** 2).sum(0) <= r ** 2
        hu[m] = rng.uniform(450, 1300); lab[m] = 1
    if rng.random() < 0.5:                                        # contrast tube that must NOT be called stone
        y = int(rng.integers(6, size - 6)); hu[:, y - 2:y + 2, size // 2 - 2:size // 2 + 2] = rng.uniform(250, 380)
        hu[lab > 0] = np.where(lab[lab > 0] > 0, hu[lab > 0], 0)
    return scale(hu + rng.normal(0, 6, hu.shape).astype(np.float32)), lab


def build_net(device):
    from monai.networks.nets import UNet
    return UNet(spatial_dims=3, in_channels=1, out_channels=2, channels=(8, 16, 32), strides=(2, 2), num_res_units=1).to(device)


def dice_fg(pred, lab):
    inter = float((pred * lab).sum()); den = float(pred.sum() + lab.sum())
    return 1.0 if den == 0 else 2 * inter / den


def run_synthetic(a, torch, device):
    from monai.losses import DiceFocalLoss
    rng = np.random.default_rng(a.seed); torch.manual_seed(a.seed)
    net = build_net(device); loss_fn = DiceFocalLoss(to_onehot_y=True, softmax=True)
    opt = torch.optim.AdamW(net.parameters(), lr=3e-3)
    val = [synthetic_patch(np.random.default_rng(1000 + i)) for i in range(12)]

    def evaluate():
        net.eval(); ds = []
        with torch.no_grad():
            for x, y in val:
                p = net(torch.from_numpy(x)[None, None].to(device)).argmax(1)[0].cpu().numpy().astype(np.float32)
                ds.append(dice_fg(p, y))
        net.train(); return float(np.mean(ds))
    before = evaluate(); losses = []; t0 = time.time()
    for step in range(a.steps):
        batch = [synthetic_patch(rng) for _ in range(a.batch)]
        x = torch.from_numpy(np.stack([b[0] for b in batch]))[:, None].to(device)
        y = torch.from_numpy(np.stack([b[1] for b in batch]))[:, None].long().to(device)
        opt.zero_grad(); loss = loss_fn(net(x), y); loss.backward(); opt.step(); losses.append(loss.item())
    after = evaluate()
    return dict(mode="synthetic", steps=a.steps, seconds=round(time.time() - t0, 1), loss_first10=round(float(np.mean(losses[:10])), 4),
                loss_last10=round(float(np.mean(losses[-10:])), 4), val_dice_before=round(before, 3), val_dice_after=round(after, 3),
                params=int(sum(p.numel() for p in net.parameters())), device=str(device))


def run_nifti(a, torch, device):
    from monai.data import DataLoader, Dataset
    from monai.inferers import sliding_window_inference
    from monai.losses import DiceFocalLoss
    from monai.transforms import (Compose, EnsureChannelFirstd, LoadImaged, Orientationd, RandCropByPosNegLabeld,
                                  RandFlipd, ScaleIntensityRanged)
    imgs, labs = sorted(sum([glob.glob(p) for p in a.images], [])), sorted(sum([glob.glob(p) for p in a.labels], []))
    if len(imgs) != len(labs) or not imgs:
        sys.exit(f"need equal, non-zero numbers of images and labels (got {len(imgs)} / {len(labs)})")
    keys = ["image", "label"]; roi = (a.patch,) * 3
    base = [LoadImaged(keys=keys), EnsureChannelFirstd(keys=keys), Orientationd(keys=keys, axcodes="RAS"),
            ScaleIntensityRanged(keys="image", a_min=HU_MIN, a_max=HU_MAX, b_min=0.0, b_max=1.0, clip=True)]
    train_tf = Compose(base + [RandCropByPosNegLabeld(keys=keys, label_key="label", spatial_size=roi, pos=3, neg=1, num_samples=a.batch),
                               RandFlipd(keys=keys, prob=0.5, spatial_axis=0)])
    val_pairs = list(zip(sorted(sum([glob.glob(p) for p in (a.val_images or a.images)], [])),
                         sorted(sum([glob.glob(p) for p in (a.val_labels or a.labels)], []))))
    torch.manual_seed(a.seed); net = build_net(device); loss_fn = DiceFocalLoss(to_onehot_y=True, softmax=True)
    opt = torch.optim.AdamW(net.parameters(), lr=3e-3)
    loader = DataLoader(Dataset([{"image": i, "label": l} for i, l in zip(imgs, labs)], train_tf), batch_size=1, shuffle=True, num_workers=0)
    val_ds = Dataset([{"image": i, "label": l} for i, l in val_pairs], Compose(base))

    def evaluate():
        net.eval(); ds = []
        with torch.no_grad():
            for d in DataLoader(val_ds, batch_size=1):
                p = sliding_window_inference(d["image"].to(device), roi, 2, net, overlap=0.25).argmax(1)[0].cpu().numpy().astype(np.float32)
                ds.append(dice_fg(p, d["label"][0, 0].numpy()))
        net.train(); return float(np.mean(ds))
    before = evaluate(); losses = []; t0 = time.time(); step = 0
    while step < a.steps:
        for d in loader:
            x, y = d[0]["image"] if isinstance(d, list) else d["image"], d[0]["label"] if isinstance(d, list) else d["label"]
            x, y = x.reshape(-1, 1, *roi).to(device), y.reshape(-1, 1, *roi).long().to(device)
            opt.zero_grad(); loss = loss_fn(net(x), y); loss.backward(); opt.step(); losses.append(loss.item()); step += 1
            if step >= a.steps:
                break
    after = evaluate()
    return dict(mode="nifti", n_train=len(imgs), n_val=len(val_pairs), steps=a.steps, seconds=round(time.time() - t0, 1),
                loss_first10=round(float(np.mean(losses[:10])), 4), loss_last10=round(float(np.mean(losses[-10:])), 4),
                val_dice_before=round(before, 3), val_dice_after=round(after, 3), device=str(device))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--mode", choices=["synthetic", "nifti"], default="synthetic")
    ap.add_argument("--images", nargs="*", default=[]); ap.add_argument("--labels", nargs="*", default=[])
    ap.add_argument("--val-images", nargs="*", default=None); ap.add_argument("--val-labels", nargs="*", default=None)
    ap.add_argument("--steps", type=int, default=60); ap.add_argument("--batch", type=int, default=4)
    ap.add_argument("--patch", type=int, default=32); ap.add_argument("--seed", type=int, default=0)
    ap.add_argument("--device", default="cpu"); ap.add_argument("--out", default="reports/monai_smoke_test")
    a = ap.parse_args()
    import torch, monai
    torch.set_num_threads(1)
    device = torch.device(a.device)
    res = run_synthetic(a, torch, device) if a.mode == "synthetic" else run_nifti(a, torch, device)
    res.update(torch=torch.__version__, monai=monai.__version__,
               warning="TOY network, a few dozen steps. Not a usable stone model. Metrics prove the code runs, not clinical performance.")
    os.makedirs(os.path.dirname(os.path.abspath(a.out)) or ".", exist_ok=True)
    json.dump(res, open(a.out + ".json", "w"), indent=2)
    print(json.dumps(res, indent=2))


if __name__ == "__main__":
    main()
