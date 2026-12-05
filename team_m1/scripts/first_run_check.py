"""ONE command to find out what works on YOUR machine:   python scripts/first_run_check.py
Prints a PASS/FAIL list. Send me the FAIL lines (and the traceback under them) and I will fix them."""
import importlib, os, subprocess, sys, tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
os.chdir(ROOT); sys.path.insert(0, ROOT)
results = []


def step(name, fn):
    try:
        detail = fn()
        results.append((name, True, detail or ""))
    except Exception as e:
        results.append((name, False, f"{type(e).__name__}: {e}"))


def run(cmd):
    p = subprocess.run(cmd, capture_output=True, text=True, cwd=ROOT)
    if p.returncode:
        raise RuntimeError((p.stdout + p.stderr)[-1500:])
    return p.stdout.strip().splitlines()[-1] if p.stdout.strip() else ""


step("Python >= 3.10", lambda: sys.version.split()[0] if sys.version_info >= (3, 10) else (_ for _ in ()).throw(RuntimeError(sys.version)))
for lib in ["numpy", "scipy", "pydicom", "nibabel", "fastapi", "sqlalchemy", "pydantic", "httpx", "jwt", "reportlab", "multipart", "pytest"]:
    step(f"import {lib}", lambda lib=lib: getattr(importlib.import_module(lib), "__version__", "ok"))
step("pure tests (no extra libs)", lambda: run([sys.executable, "scripts/run_pure_tests.py"]))
step("pytest (everything)", lambda: run([sys.executable, "-m", "pytest", "-q", "-x", "--no-header"]))
tmp = tempfile.mkdtemp()
step("make synthetic DICOM", lambda: run([sys.executable, "scripts/make_synthetic_dicom.py", f"{tmp}/dicom"]))
step("process DICOM -> NIfTI", lambda: run([sys.executable, "-m", "surgitwin_ct.cli", "process", f"{tmp}/dicom", "--patient-id", "ST-P001",
                                            "--study-id", "STUDY-001", "--out", f"{tmp}/studies", "--synthetic"]))
step("validate delivery (my checker)", lambda: run([sys.executable, "-m", "surgitwin_ct.cli", "validate", f"{tmp}/studies/STUDY-001/processed"]))
step("validate with Member 2's validator", lambda: run([sys.executable, "tools/validate_ct_input_member2.py", f"{tmp}/studies/STUDY-001/processed"]))
print("\n==== SurgiTwin first-run check ====")
for n, ok, d in results:
    print(("PASS  " if ok else "FAIL  ") + n + (f"   [{d.splitlines()[0][:90]}]" if d and ok else ""))
    if not ok:
        print("      " + d.replace("\n", "\n      "))
bad = [n for n, ok, _ in results if not ok]
print(f"\n{len(results) - len(bad)}/{len(results)} passed" + ("" if not bad else f"  -> send me the FAIL blocks above"))
sys.exit(1 if bad else 0)
