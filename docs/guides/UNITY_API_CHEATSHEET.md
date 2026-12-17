# SurgiTwin Unity API Cheatsheet (`team_m1` Backend)

All examples below are taken directly from running `team_m1/scripts/e2e_unity_like.py` against a live `uvicorn backend.app.main:app` server (`REQUIRE_AUTH=1`, `API_KEYS="svc-key:service,doc-key:doctor"`).

---

## 1. Base URL & Authentication

- **Base URL (local):** `http://127.0.0.1:8000` (Swagger docs at `/docs`)
- **Required Auth Header (choose one):**
  - API Key mode: `X-API-Key: <key>` (role `service` for simulator/pipeline, `doctor` for clinician review; `doctor` can read patients/models and run sessions/reports, while `service`/`admin` can also register patients/studies/models)
  - JWT Login mode: `Authorization: Bearer <access_token>` (obtained from `POST /api/auth/login`, 8 h TTL)

---

## 2. Batching & Event Type Rules (`POST /api/sessions/{session_id}/events`)

- **Batch limit (`MAX_BATCH`):** **1 to 1000 events** per request (send a JSON array `[...]` of events, or a single JSON object). Requests with `0` or `> 1000` events return `422`.
- **Allowed `event_type` values (12):**
  `instrument_insertion`, `instrument_withdrawal`, `instrument_rotation`, `tip_articulation`, `collision` *(use this for wall contact; `"wall_contact"` is rejected with 422)*, `laser_activation`, `laser_deactivation`, `fragment_generation`, `basket_opening`, `basket_closing`, `fragment_capture`, `fragment_retrieval`.
- **`position`:** `[x, y, z]` in **Unity world metres** (3 finite floats) or `null`.
- **`timestamp`:** ISO-8601 UTC (or with timezone offset, normalized to UTC on ingest).
- **`session_id` inside each event:** Optional; if provided, it must match `{session_id}` in the URL (`422` otherwise).

---

## 3. Endpoints Needed by Unity

### 3.1 List Patients — `GET /api/patients`
**Response (`200 OK`):**
```json
[
  {
    "patient_id": "ST-TEST-SYN",
    "age_years": null,
    "sex": null,
    "created_utc": "2026-12-05T12:11:46.286980"
  }
]
```

### 3.2 Get Patient & Studies — `GET /api/patients/{patient_id}`
**Response (`200 OK`):**
```json
{
  "patient_id": "ST-TEST-SYN",
  "age_years": null,
  "sex": null,
  "created_utc": "2026-12-05T12:11:46.286980",
  "studies": [
    {
      "study_id": "STUDY-SYN-001",
      "patient_id": "ST-TEST-SYN",
      "scan_date": null,
      "status": "registered",
      "model_status": "ready",
      "ct_file_reference": "STUDY-SYN-001/",
      "series_uid": null,
      "contrast_phase": null,
      "status_message": null,
      "radiology_report": null,
      "radiology_report_file": null,
      "created_utc": "2026-12-05T12:11:46.325885"
    }
  ]
}
```

### 3.3 Get Latest Model Package for Study — `GET /api/models/by-study/{study_id}`
**Response (`200 OK`):**
```json
{
  "model_id": "MODEL-EC82171D",
  "study_id": "STUDY-SYN-001",
  "patient_id": "ST-TEST-SYN",
  "is_synthetic": true,
  "files": [
    {
      "name": "centerlines.json",
      "bytes": 46054,
      "url": "/api/models/MODEL-EC82171D/files/centerlines.json"
    },
    {
      "name": "kidney_left.glb",
      "bytes": 481332,
      "url": "/api/models/MODEL-EC82171D/files/kidney_left.glb"
    },
    {
      "name": "kidney_right.glb",
      "bytes": 481340,
      "url": "/api/models/MODEL-EC82171D/files/kidney_right.glb"
    },
    {
      "name": "metadata.json",
      "bytes": 13241,
      "url": "/api/models/MODEL-EC82171D/files/metadata.json"
    },
    {
      "name": "stone_001.glb",
      "bytes": 73324,
      "url": "/api/models/MODEL-EC82171D/files/stone_001.glb"
    },
    {
      "name": "stone_002.glb",
      "bytes": 73324,
      "url": "/api/models/MODEL-EC82171D/files/stone_002.glb"
    },
    {
      "name": "stone_003.glb",
      "bytes": 20040,
      "url": "/api/models/MODEL-EC82171D/files/stone_003.glb"
    }
  ],
  "metadata": { "...": "full Contract 3 metadata.json object" },
  "created_utc": "2026-12-05T12:11:46.586659"
}
```

### 3.4 Download Model Files — `GET /api/models/{model_id}/files/{name}`
- Allowed filenames: any `*.glb` (including `*_collision.glb`), `metadata.json`, and `centerlines.json`.
- Path separators (`/`, `\`) or `..` return `400` / `404`.
- **Response (`200 OK`):** Raw binary `model/gltf-binary` (`.glb`) or `application/json` (`.json`).

### 3.5 Start Simulation Session — `POST /api/sessions`
**Request:**
```json
{
  "study_id": "STUDY-SYN-001",
  "procedure": "RIRS",
  "model_id": "MODEL-EC82171D"
}
```
*(Allowed `procedure` values: `"RIRS"`, `"PCNL"`, `"ESWL"`; `model_id` optional, defaults to latest model for study.)*

**Response (`201 Created`):**
```json
{
  "session_id": "SESSION-3D508997",
  "study_id": "STUDY-SYN-001",
  "model_id": "MODEL-EC82171D",
  "procedure": "RIRS",
  "status": "active",
  "started_utc": "2026-12-05T12:11:47.694088Z",
  "ended_utc": null,
  "event_count": 0
}
```

### 3.6 Send Event Batch — `POST /api/sessions/{session_id}/events`
**Request (list of up to 1000 events; 2 of 20 shown):**
```json
[
  {
    "session_id": "SESSION-3D508997",
    "event_type": "instrument_insertion",
    "timestamp": "2026-12-05T12:00:00Z",
    "instrument_id": "scope_01",
    "position": [0.045, -0.12, -0.03],
    "event_parameters": { "depth_mm": 15.0 }
  },
  {
    "session_id": "SESSION-3D508997",
    "event_type": "collision",
    "timestamp": "2026-12-05T12:00:03Z",
    "instrument_id": "scope_01",
    "position": [0.046, -0.055, -0.03],
    "event_parameters": { "contact_kind": "wall_contact", "structure": "ureter_right" }
  }
]
```
**Response (`201 Created`):**
```json
{
  "session_id": "SESSION-3D508997",
  "accepted": 20
}
```

### 3.7 End Simulation Session — `POST /api/sessions/{session_id}/end`
*(Optional query param `?outcome=completed` or `?outcome=aborted`; defaults to `completed`.)*

**Response (`200 OK`):**
```json
{
  "session_id": "SESSION-3D508997",
  "study_id": "STUDY-SYN-001",
  "model_id": "MODEL-EC82171D",
  "procedure": "RIRS",
  "status": "completed",
  "started_utc": "2026-12-05T12:11:47.694088",
  "ended_utc": "2026-12-05T12:11:47.733668Z",
  "event_count": 20
}
```

### 3.8 Generate Report — `POST /api/reports`
**Request:**
```json
{
  "session_id": "SESSION-3D508997"
}
```
**Response (`201 Created`):**
```json
{
  "report_id": "REPORT-8FD083FE",
  "session_id": "SESSION-3D508997",
  "study_id": "STUDY-SYN-001",
  "patient_id": "ST-TEST-SYN",
  "procedure": "RIRS",
  "created_utc": "2026-12-05T12:11:47.760708Z",
  "summary": {
    "event_count": 20,
    "total_duration_s": 0.04,
    "event_counts": {
      "instrument_insertion": 7,
      "collision": 5,
      "laser_activation": 2,
      "laser_deactivation": 2,
      "fragment_generation": 4
    },
    "collision_count": 5,
    "instrument_path_length_mm": 146.54,
    "instrument_path_note": "sum of straight segments between recorded events (lower bound of true path)",
    "laser_activation_count": 2,
    "laser_active_duration_s": 4.5,
    "laser_pulse_count": 60,
    "laser_delivered_energy_j": 42.0,
    "laser_left_active_at_end": false,
    "fragment_count_generated": 4,
    "fragments_retrieved": 0,
    "retrieved_volume_mm3": 0.0,
    "residual_fragment_volume_mm3": 64.0,
    "residual_fragment_count": 3,
    "initial_stone_volume_mm3": 585.0,
    "disclaimer": "Descriptive simulation metrics only. Not a validated clinical outcome or a measure of surgical competence. Fragmentation/physics models are uncalibrated unless stated otherwise.",
    "session_status": "completed",
    "data_warning": "SYNTHETIC / TEST anatomy was used in this session"
  }
}
```

### 3.9 Download Report PDF — `GET /api/reports/{report_id}/pdf`
- **Response (`200 OK`):** `application/pdf` binary starting with `%PDF`, containing `patient_id`, study/session metadata, descriptive metrics table, `data_warning` (when `is_synthetic`), and the clinical disclaimer.

---

## 4. Common HTTP Error Codes

| Status | Meaning |
|---|---|
| `400` | Disallowed file extension on `/files/{name}`, path traversal attempt, or bad zip |
| `401` | Missing or invalid `X-API-Key` or expired/invalid `Authorization: Bearer` JWT |
| `403` | Authenticated role lacks permission (e.g., `doctor` calling a `service`-only upload/registration endpoint) |
| `404` | Patient, study, model, session, report, or file not found (e.g., `no anatomical model available for {study_id}`) |
| `409` | Duplicate `patient_id`/`study_id`, or posting events/ending an already-completed session |
| `413` | Upload exceeds `MAX_UPLOAD_MB` / `MAX_UNZIPPED_MB` |
| `422` | Pydantic validation failure (`patient_id` not `ST-...`, unknown `event_type`, `session_id` mismatch, batch > 1000, extra forbidden fields, or invalid model package) |
