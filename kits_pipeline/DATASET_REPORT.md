# Dataset Investigation Report — SurgiTwin – 3D Medical Reconstruction

Date: 2026-12-02  
Investigated against `AGENT_RULES.md` (real data only; preserve voxel spacing/origin/orientation in mm; do not treat unordered 2D slices as 3D volumes; do not claim kidney stone segmentation unless verified; ~2-hour prototype budget).

---

## 1. Comparison Table

| Dataset | File Format | Complete 3D Volumes? | Voxel Spacing & Slice Ordering Recoverable? | Masks & Labels | Total Download Size | Login / Request / Licence | Suitability for 2-Hour DICOM/NIfTI-to-3D Prototype |
|---|---|---|---|---|---|---|---|
| **1. Zenodo Kidney & Kidney Stone Segmentation** (`zenodo.org/records/6042410`) | NIfTI (per record description) | Yes (260 unenhanced abdominal CT scans; per description) | **UNVERIFIED** (files hidden behind restricted access; NIfTI headers expected to store spacing/affine) | Yes: `"kidney"` and `"kidney stone"` (per description; exact integer label IDs **UNVERIFIED**) | **UNVERIFIED** (`files: []` in Zenodo REST API due to restricted access) | **Restricted access** — requires Zenodo login + submitting an access request for owner approval; license field is `None` (**UNVERIFIED**) | **Unsuitable** — blocked by manual access approval; cannot obtain data within a 2-hour window |
| **2. RenSeg-KidneyCT** (`data.mendeley.com/datasets/rxfk6t8f6x/2`) | 2D JPEG (`.jpg`, `image/jpeg`; 8,737 files verified via Mendeley public API) | **No** — 8,737 individual 2D axial/coronal JPEG images (`folders: []`) | **No** — `.jpg` images strip DICOM/NIfTI 3D voxel spacing, origin, orientation, and slice ordering | **UNVERIFIED / No separate mask files in file list** — all 8,737 `.jpg` files (`Normal-`: 5,077, `Tumor-`: 2,283, `Stone-`: 1,377) account for 100% of dataset bytes; description mentions nephrologist-verified annotations for Calculi and Carcinoma, but no mask files appear in the Mendeley file list | **1.32 GB** (`1,319,468,645` bytes verified across 8,737 files) | Public download (no login required via Mendeley file URLs); **CC BY 4.0** (article & DOI citation requested) | **Unsuitable** — 2D JPEGs cannot be reconstructed into metric 3D volumes (violates Rules #3 and #5) |
| **3. KiTS23** (`kits-challenge.org/kits23/`, `neheller/kits23`, HF `neheller/KiTS-Challenge-Imaging`) | Compressed NIfTI (`.nii.gz`); original DICOMs for KiTS cases 00000–00299 also public in TCIA `C4KC-KiTS` | **Yes** — 489 complete 3D abdominal CT training volumes + 489 ground-truth segmentations | **Yes** — verified directly in downloaded `case_00064`: shape `(53, 512, 512)`, spacing `[5.0, 0.7031, 0.7031]` mm, NIfTI-1 affine; TCIA `C4KC-KiTS` DICOM slices carry full DICOM spatial tags | Yes — verified in `kits23/configuration/labels.py` and `case_00064/segmentation.nii.gz`: `0` = background, `1` = kidney, `2` = tumor, `3` = cyst (**no kidney stone label**) | **~42.26 GB** total (489 images = `42.12 GB` + 489 segmentations = `143.4 MB` on HuggingFace). Single case `case_00064`: `21.72 MB` image + `87.8 KB` mask | **No login or approval required** (public GitHub + non-gated HuggingFace + public TCIA NBIA API). **CC BY-NC-SA 4.0** (KiTS23) / **CC BY 3.0** (`C4KC-KiTS` DICOMs) | **Ideal (Best Fit)** — real 3D NIfTI volumes + matching TCIA DICOM series, clean spacing/orientation, multi-class masks, single-case download in seconds |
| **4. KSSD2025** (`kaggle.com/datasets/murillobouzon/kssd2025-kidney-stone-segmentation-dataset`) | 2D TIF (`.tif`, verified in Kaggle `view` API description) | **No** — 838 selected 2D axial CT slices containing stones (subset of Islam et al.'s 12,446 2D images) | **No** — 2D TIF slices lack 3D voxel spacing, origin, orientation, and slice ordering | Yes — binary segmentation masks for kidney stone regions (thresholding + connected components + manual refinement; exact pixel encoding e.g. `0/255` vs `0/1` **UNVERIFIED**) | **305.38 MB** uncompressed (`305,376,428` bytes in Kaggle `view` API; `82,320,796` bytes / ~82.3 MB compressed in Kaggle `list` API) | **Kaggle login / API credentials required**; license listed as `"Unknown"` (`"Datafiles © Nazmul Islam"`) | **Unsuitable** — isolated 2D TIF slices with no 3D volume, spacing, or slice ordering (violates Rules #3 and #5) |

---

## 2. Verification Notes by Source

1. **Zenodo 6042410** (`https://zenodo.org/api/records/6042410`):
   - Verified `access_right: "restricted"`, `files: []`, `license: None`, and description: 260 unenhanced abdominal CT scans (2018–2020, First Affiliated Hospital of Guangzhou Medical University) converted to NIfTI and annotated in 3D Slicer with `"kidney"` and `"kidney stone"` labels, split into 5 parts.
   - Because files are restricted, file sizes, NIfTI header geometry, and mask integer values could not be verified directly (`UNVERIFIED`).
2. **RenSeg-KidneyCT** (`https://data.mendeley.com/datasets/rxfk6t8f6x/2` and `https://data.mendeley.com/public-api/datasets/rxfk6t8f6x`):
   - Verified `version: 2`, `data_licence: CC BY 4.0`, `size: 1319468645` bytes, `folders: []`, and `files`: exactly `8,737` `.jpg` (`image/jpeg`) files (`Normal-`: 5,077, `Tumor-`: 2,283, `Stone-`: 1,377) summing to `1,319,468,645` bytes.
   - No `.nii`, `.nii.gz`, `.dcm`, or separate mask files are present in the Mendeley file listing.
3. **KiTS23** (`https://kits-challenge.org/kits23/`, `https://github.com/neheller/kits23`, `https://huggingface.co/datasets/neheller/KiTS-Challenge-Imaging`, and TCIA `C4KC-KiTS`):
   - Verified `neheller/KiTS-Challenge-Imaging` is public (`gated: false`, `private: false`, `cc-by-nc-sa-4.0`) with 489 files in `images/` (`42.12 GB`) and 489 files in `segmentations/` (`143.4 MB`).
   - Verified `kits23/configuration/labels.py` defines `KITS_LABEL_NAMES = {1: "kidney", 2: "tumor", 3: "cyst"}`.
   - Verified `case_00064` contains kidney (2 instances), tumor (1 instance), and cyst (8 instances) in GitHub `dataset/case_00064/instances/`, and verified unique values `[0, 1, 2, 3]` in `segmentation.nii.gz`.
   - Verified TCIA NBIA REST API (`Collection=C4KC-KiTS`) serves 621 public CT/Segmentation DICOM series without authentication, including `KiTS-00064` arterial series (`53` slices, `27.97 MB`).
4. **KSSD2025** (`https://www.kaggle.com/api/v1/datasets/view/murillobouzon/kssd2025-kidney-stone-segmentation-dataset`):
   - Verified `totalBytesNullable: 305376428` (`305.38 MB`), `Image Format: TIF`, `Total Annotated Images: 838`, `View: Axial`, derived from Islam et al. (2022) 2D CT Kidney Dataset (`82,320,796` bytes compressed in Kaggle dataset list API), `licenseNameNullable: "Unknown"`.

---

## 3. Recommended Dataset

**Recommendation: KiTS23 (`case_00064` for prototype development) + paired TCIA `C4KC-KiTS` DICOM series (`KiTS-00064` arterial).**

Why KiTS23 wins for this 2-hour prototype:
- True 3D NIfTI volumes (`.nii.gz`) with preserved physical voxel spacing, origin, and orientation (Rule #3).
- Real, radiologist-annotated multi-class ground-truth masks (`1=kidney`, `2=tumor`, `3=cyst`) already verified on `case_00064` — allowing immediate multi-structure 3D surface reconstruction and validation without training any model (Rule #2).
- Paired original DICOM series (`C4KC-KiTS`) for the exact same patient (`KiTS-00064`, 53 slices) lets us test both the NIfTI and DICOM loading pipelines end-to-end on real clinical CT data.
- **Important scope note (Rule #4):** KiTS23 segments **kidney, renal tumor, and renal cyst** — it does **not** contain or verify kidney stone segmentation.

---

## 4. Fastest Way to Download One Case (NIfTI + DICOM)

Instead of running `kits23_download_data` (which downloads all 489 cases / `42.12 GB`), fetch a single compact case directly via HTTPS from HuggingFace and TCIA's public NBIA REST API. **This has already been downloaded into `data/sample/`**; the exact reproducible PowerShell commands are documented below:

### A. Single NIfTI Case (`case_00064`: imaging + segmentation, ~21.8 MB total)
```powershell
New-Item -ItemType Directory -Force -Path "data/sample/kits23_case_00064" | Out-Null
Invoke-WebRequest -Uri "https://huggingface.co/datasets/neheller/KiTS-Challenge-Imaging/resolve/main/images/case_00064.nii.gz" -OutFile "data/sample/kits23_case_00064/imaging.nii.gz"
Invoke-WebRequest -Uri "https://huggingface.co/datasets/neheller/KiTS-Challenge-Imaging/resolve/main/segmentations/case_00064.nii.gz" -OutFile "data/sample/kits23_case_00064/segmentation.nii.gz"
```

### B. Single DICOM Series (`C4KC-KiTS` `KiTS-00064` arterial CT, 53 slices, ~28.0 MB)
```powershell
New-Item -ItemType Directory -Force -Path "data/sample/c4kc_kits_00064_dicom" | Out-Null
Invoke-WebRequest -Uri "https://services.cancerimagingarchive.net/nbia-api/services/v1/getImage?SeriesInstanceUID=1.3.6.1.4.1.14519.5.2.1.6919.4624.590821776810782267020376827335" -OutFile "data/sample/c4kc_kits_00064_dicom.zip"
Expand-Archive -Path "data/sample/c4kc_kits_00064_dicom.zip" -DestinationPath "data/sample/c4kc_kits_00064_dicom" -Force
Remove-Item "data/sample/c4kc_kits_00064_dicom.zip"
```

---

## 5. Current Local Workspace State (`data/`)

Folders created:
- `data/sample/`
- `data/outputs/` (empty, ready for exported meshes/artifacts)

Verified files currently in `data/sample/`:
- `data/sample/kits23_case_00064/imaging.nii.gz` — `21,721,710` bytes (`shape=(53, 512, 512)`, `pixdim=[5.0, 0.7031, 0.7031]` mm)
- `data/sample/kits23_case_00064/segmentation.nii.gz` — `87,768` bytes (`shape=(53, 512, 512)`, `pixdim=[5.0, 0.7031, 0.7031]` mm, verified labels `[0, 1, 2, 3]`)
- `data/sample/c4kc_kits_00064_dicom/` — `53` `.dcm` files (`00000001.dcm`–`00000053.dcm`, ~`527,766`–`527,770` bytes each) + `LICENSE` (`2,788` bytes), total `27,974,554` bytes.

Manual steps required from user: **None** (sample NIfTI case, ground-truth segmentation mask, and paired DICOM series are already downloaded and verified locally).
