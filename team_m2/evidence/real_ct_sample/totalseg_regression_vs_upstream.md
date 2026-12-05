# Segmentation evaluation

**Reference kind:** `model_output`

> The reference is ANOTHER MODEL'S OUTPUT, not human annotation. This is a regression / reproducibility check only. It does not measure accuracy.

| Structure | Dice | IoU | Sensitivity | Precision | Mean surf. dist (mm) | HD95 (mm) | Hausdorff max (mm) |
|---|---|---|---|---|---|---|---|
| kidney_left | 0.9746 | 0.9504 | 0.9646 | 0.9847 | 0.3803 | 3.0 | 6.0 |
| kidney_right | 0.9642 | 0.9308 | 0.9457 | 0.9833 | 0.7015 | 4.2426 | 13.0767 |
