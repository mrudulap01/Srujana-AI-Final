"""Minimal runner so the dependency-light tests run even without pytest installed."""
import importlib, sys, traceback, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
mods = sys.argv[1:] or ["tests.test_geometry_hu", "tests.test_preprocess", "tests.test_series_assembly", "tests.test_metrics", "tests.test_auth_pdf", "tests.test_pipeline_flow_stubs"]
ok = fail = 0
for m in mods:
    mod = importlib.import_module(m)
    for name in sorted(n for n in dir(mod) if n.startswith("test_")):
        try:
            getattr(mod, name)(); ok += 1; print("PASS", m.split('.')[-1], name)
        except Exception:
            fail += 1; print("FAIL", m.split('.')[-1], name); traceback.print_exc()
print(f"\n{ok} passed, {fail} failed"); sys.exit(1 if fail else 0)
