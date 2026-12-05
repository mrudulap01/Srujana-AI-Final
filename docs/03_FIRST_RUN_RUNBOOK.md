# First run (15 minutes)
1. `python -m venv .venv` and activate it. `pip install -r requirements.txt`
2. `python scripts/first_run_check.py`  -> shows PASS/FAIL for libraries, all tests, a synthetic-DICOM pipeline run, and Member 2's validator.
3. Everything PASS? Start the API: `uvicorn backend.app.main:app --reload` and open http://localhost:8000/docs
4. Any FAIL? Copy the FAIL block (with the traceback under it) to me. Typical causes: library version differences, missing `python-multipart`, Windows path issues.
5. Real CT: `python -m surgitwin_ct.cli process <dicom_folder> --patient-id ST-P001 --study-id STUDY-001 --out studies` then send `studies/STUDY-001/processed/` to Member 2 to validate.
Compressed DICOM (JPEG/JPEG2000) additionally needs `pip install pylibjpeg pylibjpeg-libjpeg pylibjpeg-openjpeg`.
