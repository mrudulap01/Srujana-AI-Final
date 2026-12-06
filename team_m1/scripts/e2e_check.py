"""Full automatic flow through the REAL API in one process:
register patient+study -> upload DICOM zip -> POST /api/process -> (CT -> kidneys -> stones -> meshes) -> GET model -> download GLB.
  python scripts/e2e_check.py <dicom_folder> [masks_folder_for_test]
Without a masks folder it uses TotalSegmentator (must be installed; see docs). The masks-folder form is a TEST shortcut."""
import io, os, sys, tempfile, zipfile
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
tmp = tempfile.mkdtemp(prefix="st_e2e_")
os.environ.update(DATABASE_URL=f"sqlite:///{tmp}/e2e.db", STORAGE_ROOT=f"{tmp}/studies")
os.environ.pop("API_KEYS", None)
if len(sys.argv) > 2:
    os.environ["SEGMENTATION_METHOD"] = "folder:" + os.path.abspath(sys.argv[2])
sys.path.insert(0, ROOT)
from fastapi.testclient import TestClient
from backend.app.main import app

buf = io.BytesIO()
with zipfile.ZipFile(buf, "w") as z:
    for f in sorted(os.listdir(sys.argv[1])):
        z.write(os.path.join(sys.argv[1], f), f)
with TestClient(app) as c:
    assert c.post("/api/patients", json={"patient_id": "ST-P001"}).status_code == 201
    assert c.post("/api/studies", json={"patient_id": "ST-P001", "study_id": "STUDY-001"}).status_code == 201
    r = c.post("/api/studies/STUDY-001/upload", files={"file": ("ct.zip", buf.getvalue())}); print("upload", r.status_code)
    r = c.post("/api/process", json={"study_id": "STUDY-001"}); print("process", r.status_code, r.json()["job_id"])
    j = c.get(f"/api/process/{r.json()['job_id']}").json()
    print("job:", j["status"], j.get("error_code"), j.get("message"))
    st = c.get("/api/studies/STUDY-001").json(); print("study:", st["status"], "| model_status:", st["model_status"])
    mr = c.get("/api/models/by-study/STUDY-001")
    print("model:", mr.status_code)
    if mr.status_code == 200:
        m = mr.json()
        print([f["name"] for f in m["files"]])
        g = c.get(m["files"][0]["url"]); print("GLB download:", g.status_code, g.content[:4], len(g.content), "bytes")
        for s in m["metadata"]["structures"]:
            if s["type"] == "stone":
                e = s["measurements"].get("estimates") or {}
                print(" ", s["id"], s["measurements"]["volume_mm3"], "mm3", e.get("composition_estimate", "n/a"), e.get("estimated_mass_mg", "n/a"), "mg")
    sys.exit(0 if j["status"] == "modelled" and mr.status_code == 200 else 1)
