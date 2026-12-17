# NON-NEGOTIABLE RULES — SurgiTwin – 3D Medical Reconstruction

1. Use only REAL uploaded data. Never hardcode or fake meshes, masks, or anatomy.
2. Do not train any model. Pretrained tools only (TotalSegmentator optional).
3. Preserve voxel spacing, origin and orientation. Meshes must be in physical millimetres.
4. Do not claim any model segments kidney stones unless verified.
5. Do not treat a pile of 2D slices as a 3D volume unless ordering and spacing are known.
6. Stack: Python, Streamlit, SimpleITK, nibabel, pydicom, numpy, scikit-image, trimesh, plotly. No Unity, no surgical simulation, no unrelated features.
7. Keep the architecture simple: a small `core/` library (no Streamlit imports) + a thin `app.py`.
8. After each task, run what you built, show me the real output, and end with a short "FINAL OUTCOME" summary listing what works and what doesn't.
9. Use PowerShell-compatible commands. Create and use a virtual environment in `.venv`.
