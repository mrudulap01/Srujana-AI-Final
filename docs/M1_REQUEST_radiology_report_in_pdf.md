# Member 1 Request: Include `Study.radiology_report` in Simulation Report PDF

**Requested by:** Member 3 / Console Integration  
**Target files (`team_m1`):**
- `team_m1/backend/app/routers/reports.py`
- `team_m1/backend/app/report_pdf.py`
- `team_m1/backend/app/schemas.py` (optional, if exposed on `ReportOut`)

---

## Finding

Inspected `team_m1/backend/app/routers/reports.py` (lines 16–64) and `team_m1/backend/app/report_pdf.py` (lines 19–42):

1. `Study.radiology_report` is stored on the `Study` model (`POST /api/studies` JSON field `radiology_report`, or `POST /api/studies/{study_id}/radiology-report` text upload).
2. `generate_report` and `report_out` in `routers/reports.py` load `st = db.get(models.Study, s.study_pk)` (line 18) but do **not** pass `st.radiology_report` into `ReportOut` or `report_pdf.build_pdf(...)`.
3. `build_pdf(report)` in `report_pdf.py` renders only session metrics, event counts, `data_warning`, and `disclaimer`. It does **not** render the study's `radiology_report` text in `GET /api/reports/{id}/pdf`.

---

## Exact Small Change Requested

### 1. Pass `radiology_report` to `build_pdf` (and/or `ReportOut`)

In `team_m1/backend/app/routers/reports.py`, inside `report_out(r, db)` or `report_pdf(report_id, db)`:

```python
@router.get("/{report_id}/pdf", dependencies=[Depends(require("doctor", "service"))])
def report_pdf(report_id: str, db: Session = Depends(get_db)):
    """Printable PDF (SRS 10.3)."""
    from ..report_pdf import build_pdf
    r = db.scalar(select(models.Report).where(models.Report.report_id == report_id))
    if not r:
        raise HTTPException(404, "report not found")
    out = report_out(r, db)
    s = db.get(models.SimSession, r.session_pk)
    st = db.get(models.Study, s.study_pk)
    data = build_pdf({
        **out.model_dump(mode="json"),
        "radiology_report": st.radiology_report,
    })
    return Response(data, media_type="application/pdf",
                    headers={"Content-Disposition": f'attachment; filename="{report_id}.pdf"'})
```

*(Alternatively, add `radiology_report: str | None = None` to `ReportOut` in `schemas.py` and populate `radiology_report=st.radiology_report` inside `report_out(r, db)` so JSON report consumers also see it.)*

### 2. Render `radiology_report` section in `team_m1/backend/app/report_pdf.py`

In `build_pdf(report: dict)` (right before `"Event counts"` or right after `Important`):

```python
    rad_text = (report.get("radiology_report") or "").strip()
    if rad_text:
        out += [
            Spacer(1, 12),
            P("Radiology Report (De-identified Study Notes)", "Heading3"),
        ]
        for para in rad_text.splitlines():
            if para.strip():
                out.append(P(para.strip()))
```

*(Using the existing `P = lambda t, style="BodyText": Paragraph(escape(str(t)), st[style])` helper automatically XML-escapes `<`, `>`, `&` and wraps long paragraphs safely.)*

### 3. Suggested Test Addition (`team_m1/tests/test_api.py`)

Create a study with `radiology_report="Left lower-pole calculus 8 mm; no hydronephrosis."`, run/end a session, call `POST /api/reports` and `GET /api/reports/{id}/pdf`, and assert the PDF bytes extract/contain that text cleanly without errors.
