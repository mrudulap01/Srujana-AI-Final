"""Offline Word (.docx) and Excel (.xlsx) report exporters built with Python stdlib."""

from __future__ import annotations

import io
import json
from typing import Any
from xml.sax.saxutils import escape
import zipfile

SUMMARY_ROWS: list[tuple[str, str]] = [
    ("Total duration (s)", "total_duration_s"),
    ("Recorded events", "event_count"),
    ("Collisions", "collision_count"),
    ("Instrument path length (mm, lower bound)", "instrument_path_length_mm"),
    ("Laser activations", "laser_activation_count"),
    ("Laser active time (s)", "laser_active_duration_s"),
    ("Laser pulses", "laser_pulse_count"),
    ("Delivered energy (J)", "laser_delivered_energy_j"),
    ("Fragments generated", "fragment_count_generated"),
    ("Fragments retrieved", "fragments_retrieved"),
    ("Retrieved volume (mm3)", "retrieved_volume_mm3"),
    ("Residual fragments", "residual_fragment_count"),
    ("Residual fragment volume (mm3)", "residual_fragment_volume_mm3"),
    ("Initial stone volume (mm3)", "initial_stone_volume_mm3"),
]


def _col_letter(idx_0: int) -> str:
    n = idx_0 + 1
    out = []
    while n > 0:
        n, rem = divmod(n - 1, 26)
        out.append(chr(65 + rem))
    return "".join(reversed(out))


def _cell_xml(row_1: int, col_0: int, val: Any, style_idx: int = 0) -> str:
    ref = f"{_col_letter(col_0)}{row_1}"
    if isinstance(val, (int, float)) and not isinstance(val, bool):
        return f'<c r="{ref}" s="{style_idx}"><v>{val}</v></c>'
    txt = "" if val is None else str(val)
    return f'<c r="{ref}" t="inlineStr" s="{style_idx}"><is><t xml:space="preserve">{escape(txt)}</t></is></c>'


def _sheet_xml(rows: list[list[Any]], header_row: bool = True) -> str:
    lines = [
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>',
        '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">',
        "<sheetData>",
    ]
    for r_idx, row in enumerate(rows, start=1):
        style = 1 if (header_row and r_idx == 1) else 0
        cells = "".join(_cell_xml(r_idx, c_idx, val, style) for c_idx, val in enumerate(row))
        lines.append(f'<row r="{r_idx}">{cells}</row>')
    lines.append("</sheetData></worksheet>")
    return "".join(lines)


def build_report_rows(report: dict[str, Any], events: list[dict[str, Any]] | None = None) -> tuple[list[list[Any]], list[list[Any]]]:
    """Return normalized (summary_rows, timeline_rows) tables from a team_m1 ReportOut + EventOut list."""
    summary = report.get("summary") or {}
    meta_rows: list[list[Any]] = [
        ["Field", "Value"],
        ["Report ID", report.get("report_id", "")],
        ["Session ID", report.get("session_id", "")],
        ["Patient ID (pseudonym)", report.get("patient_id", "")],
        ["Study ID", report.get("study_id", "")],
        ["Procedure", report.get("procedure", "RIRS")],
        ["Session status", summary.get("session_status", "-")],
        ["Generated (UTC)", str(report.get("created_utc", ""))],
    ]
    if summary.get("data_warning"):
        meta_rows.append(["Data Warning", summary["data_warning"]])
    for label, key in SUMMARY_ROWS:
        if key in summary:
            v = summary.get(key)
            meta_rows.append([label, "n/a" if v is None else v])

    ev_counts = summary.get("event_counts") or {}
    if ev_counts:
        meta_rows.append(["Event Breakdown", ", ".join(f"{k}: {v}" for k, v in sorted(ev_counts.items()))])
    meta_rows.append(
        [
            "Note",
            summary.get("disclaimer")
            or "Recorded simulation data only - not a verified clinical outcome.",
        ]
    )

    tl_rows: list[list[Any]] = [["Seq", "Timestamp (UTC)", "Event Type", "Instrument", "Position (m)", "Parameters"]]
    for idx, ev in enumerate(events or [], start=1):
        pos = ev.get("position")
        pos_str = ", ".join(f"{float(x):.4f}" for x in pos) if isinstance(pos, list) and pos else "-"
        params = ev.get("parameters") if "parameters" in ev else ev.get("event_parameters")
        param_str = (
            ", ".join(f"{k}={v}" for k, v in sorted(params.items()))
            if isinstance(params, dict) and params
            else "-"
        )
        tl_rows.append([
            ev.get("seq", idx),
            str(ev.get("timestamp", "")),
            str(ev.get("event_type", "")),
            str(ev.get("instrument_id") or "-"),
            pos_str,
            param_str,
        ])
    return meta_rows, tl_rows


def _build_combined_log_payload(
    report: dict[str, Any],
    events: list[dict[str, Any]] | None = None,
    f9_log: dict[str, Any] | None = None,
) -> dict[str, Any]:
    """Return structured JSON log payload combining Unity F9 local log (when present) and backend events."""
    if isinstance(f9_log, dict) and f9_log.get("data"):
        raw = dict(f9_log["data"])
        traj = raw.get("trajectory") or []
        compact_traj = traj
        # Keep Word JSON crisp if F9 recorded thousands of trajectory poses
        if isinstance(traj, list) and len(traj) > 120:
            step = max(1, len(traj) // 60)
            compact_traj = traj[::step]
            if traj[-1] is not compact_traj[-1]:
                compact_traj.append(traj[-1])
        return {
            "source": "unity_f9_local_log",
            "file": f9_log.get("file_name") or f9_log.get("file_path") or "",
            "session_id": report.get("session_id", ""),
            "report_id": report.get("report_id", ""),
            "patient_id": report.get("patient_id", ""),
            "study_id": report.get("study_id", ""),
            "schema_version": raw.get("schema_version", "1.0"),
            "created_utc": raw.get("created_utc", ""),
            "duration_s": raw.get("duration_s"),
            "summary": raw.get("summary") or {},
            "events": raw.get("events") or [],
            "trajectory_total_samples": len(traj) if isinstance(traj, list) else 0,
            "trajectory_sampled": compact_traj,
        }

    return {
        "source": "backend_session_log",
        "report_id": report.get("report_id", ""),
        "session_id": report.get("session_id", ""),
        "patient_id": report.get("patient_id", ""),
        "study_id": report.get("study_id", ""),
        "procedure": report.get("procedure", "RIRS"),
        "created_utc": str(report.get("created_utc", "")),
        "summary": report.get("summary") or {},
        "events": events or [],
    }


def build_docx(
    report: dict[str, Any],
    events: list[dict[str, Any]] | None = None,
    f9_log: dict[str, Any] | None = None,
) -> bytes:
    """Build OOXML Word (.docx) with full PDF-equivalent report PLUS formatted session log JSON."""
    meta_rows, tl_rows = build_report_rows(report, events)
    log_payload = _build_combined_log_payload(report, events, f9_log)
    formatted_json = json.dumps(log_payload, indent=2, default=str)

    def _p(text: str, bold: bool = False, size_half_pt: int = 22, mono: bool = False) -> str:
        font = '<w:rFonts w:ascii="Consolas" w:hAnsi="Consolas"/>' if mono else ""
        rpr = f"<w:rPr>{font}{'<w:b/>' if bold else ''}<w:sz w:val=\"{size_half_pt}\"/></w:rPr>"
        return f'<w:p><w:r>{rpr}<w:t xml:space="preserve">{escape(str(text))}</w:t></w:r></w:p>'

    def _tbl(rows: list[list[Any]]) -> str:
        trs = []
        for r_i, row in enumerate(rows):
            tcs = []
            for cell in row:
                bold = r_i == 0
                tcs.append(f"<w:tc>{_p('' if cell is None else str(cell), bold=bold, size_half_pt=20)}</w:tc>")
            trs.append(f"<w:tr>{''.join(tcs)}</w:tr>")
        borders = (
            "<w:tblPr><w:tblBorders>"
            "<w:top w:val=\"single\" w:sz=\"4\" w:color=\"999999\"/>"
            "<w:bottom w:val=\"single\" w:sz=\"4\" w:color=\"999999\"/>"
            "<w:left w:val=\"single\" w:sz=\"4\" w:color=\"999999\"/>"
            "<w:right w:val=\"single\" w:sz=\"4\" w:color=\"999999\"/>"
            "<w:insideH w:val=\"single\" w:sz=\"4\" w:color=\"CCCCCC\"/>"
            "<w:insideV w:val=\"single\" w:sz=\"4\" w:color=\"CCCCCC\"/>"
            "</w:tblBorders></w:tblPr>"
        )
        return f"<w:tbl>{borders}{''.join(trs)}</w:tbl>"

    body_parts = [
        _p("SurgiTwin - Ureteroscopy Simulation Report", bold=True, size_half_pt=32),
        _p("Research prototype - recorded simulation data only, not a clinical outcome.", bold=False, size_half_pt=20),
        _p("Summary & Metrics", bold=True, size_half_pt=26),
        _tbl(meta_rows),
        _p("", bold=False, size_half_pt=20),
        _p(f"Recorded Event Timeline ({max(0, len(tl_rows) - 1)} event(s))", bold=True, size_half_pt=26),
        _tbl(tl_rows[:250]),
        _p("", bold=False, size_half_pt=20),
        _p(f"Session Log JSON ({log_payload.get('source', 'session_log')})", bold=True, size_half_pt=26),
    ]
    json_lines = formatted_json.splitlines()
    for line in json_lines[:1200]:
        body_parts.append(_p(line, bold=False, size_half_pt=16, mono=True))
    if len(json_lines) > 1200:
        body_parts.append(_p(f"... ({len(json_lines) - 1200} more JSON lines truncated)", bold=False, size_half_pt=18, mono=True))

    doc_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">'
        f"<w:body>{''.join(body_parts)}<w:sectPr/></w:body></w:document>"
    )

    content_types = (
        '<?xml version="1.0" encoding="UTF-8"?>'
        '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
        '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
        '<Default Extension="xml" ContentType="application/xml"/>'
        '<Override PartName="/word/document.xml" '
        'ContentType="application/vnd.openxmlformats-package.wordprocessingml.document.main+xml"/>'
        "</Types>"
    )
    rels = (
        '<?xml version="1.0" encoding="UTF-8"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        '<Relationship Id="rId1" '
        'Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" '
        'Target="word/document.xml"/>'
        "</Relationships>"
    )

    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("[Content_Types].xml", content_types)
        zf.writestr("_rels/.rels", rels)
        zf.writestr("word/document.xml", doc_xml)
    return buf.getvalue()


def build_xlsx(
    report: dict[str, Any],
    events: list[dict[str, Any]] | None = None,
    f9_log: dict[str, Any] | None = None,
) -> bytes:
    """Build Excel (.xlsx) containing ONLY the F9 session log JSON content (or session event log fallback)."""
    raw_f9 = (f9_log or {}).get("data") if isinstance(f9_log, dict) else None
    has_f9 = isinstance(raw_f9, dict) and bool(raw_f9)

    if has_f9:
        f9_sum = raw_f9.get("summary") or {}
        log_summary_rows: list[list[Any]] = [
            ["F9 Log Key", "Value"],
            ["Source File", f9_log.get("file_name") or f9_log.get("file_path") or "F9 local session JSON"],
            ["Schema Version", raw_f9.get("schema_version", "1.0")],
            ["Session ID", report.get("session_id", "")],
            ["Patient ID", report.get("patient_id", "")],
            ["Study ID", report.get("study_id", "")],
            ["Created (UTC)", raw_f9.get("created_utc", "")],
            ["Duration (s)", raw_f9.get("duration_s", "")],
        ]
        for k, v in f9_sum.items():
            log_summary_rows.append([k, v if not isinstance(v, (dict, list)) else json.dumps(v)])

        f9_events = raw_f9.get("events") or []
        ev_rows: list[list[Any]] = [["Index", "Time (s)", "Event Type", "Instrument ID", "Position [x,y,z]", "Parameters JSON"]]
        for i, ev in enumerate(f9_events, start=1):
            pos = ev.get("position")
            pos_str = ", ".join(f"{float(x):.5f}" for x in pos) if isinstance(pos, list) else "-"
            params = ev.get("parameters") or {}
            ev_rows.append([
                i,
                ev.get("time_s", ""),
                ev.get("event_type", ""),
                ev.get("instrument_id") or "-",
                pos_str,
                json.dumps(params, default=str) if params else "{}",
            ])
        if len(ev_rows) == 1 and events:
            for i, ev in enumerate(events, start=1):
                pos = ev.get("position")
                pos_str = ", ".join(f"{float(x):.5f}" for x in pos) if isinstance(pos, list) else "-"
                params = ev.get("parameters") if "parameters" in ev else ev.get("event_parameters")
                ev_rows.append([i, str(ev.get("timestamp", "")), str(ev.get("event_type", "")), str(ev.get("instrument_id") or "-"), pos_str, json.dumps(params or {}, default=str)])

        traj = raw_f9.get("trajectory") or []
        traj_rows: list[list[Any]] = [["Sample", "Time (s)", "Pos X", "Pos Y", "Pos Z", "Rot X", "Rot Y", "Rot Z", "Rot W", "Depth (m)", "Articulation (deg)", "Path"]]
        for i, tp in enumerate(traj, start=1):
            pos = tp.get("position") or [None, None, None]
            rot = tp.get("rotation") or [None, None, None, None]
            traj_rows.append([
                i,
                tp.get("time_s", ""),
                pos[0] if len(pos) > 0 else "",
                pos[1] if len(pos) > 1 else "",
                pos[2] if len(pos) > 2 else "",
                rot[0] if len(rot) > 0 else "",
                rot[1] if len(rot) > 1 else "",
                rot[2] if len(rot) > 2 else "",
                rot[3] if len(rot) > 3 else "",
                tp.get("depth_m", ""),
                tp.get("articulation_deg", ""),
                tp.get("path", ""),
            ])
    else:
        log_summary_rows = [
            ["Session Log Key", "Value"],
            ["Source", "Backend Event Log (press F9 in Unity for full local trajectory JSON)"],
            ["Session ID", report.get("session_id", "")],
            ["Report ID", report.get("report_id", "")],
            ["Patient ID", report.get("patient_id", "")],
            ["Study ID", report.get("study_id", "")],
            ["Procedure", report.get("procedure", "RIRS")],
            ["Created (UTC)", str(report.get("created_utc", ""))],
        ]
        for k, v in (report.get("summary") or {}).items():
            log_summary_rows.append([k, v if not isinstance(v, (dict, list)) else json.dumps(v)])

        ev_rows = [["Seq", "Timestamp (UTC)", "Event Type", "Instrument ID", "Position [x,y,z]", "Parameters JSON"]]
        for i, ev in enumerate(events or [], start=1):
            pos = ev.get("position")
            pos_str = ", ".join(f"{float(x):.5f}" for x in pos) if isinstance(pos, list) and pos else "-"
            params = ev.get("parameters") if "parameters" in ev else ev.get("event_parameters")
            ev_rows.append([
                ev.get("seq", i),
                str(ev.get("timestamp", "")),
                str(ev.get("event_type", "")),
                str(ev.get("instrument_id") or "-"),
                pos_str,
                json.dumps(params or {}, default=str),
            ])
        traj_rows = [["Note"], ["No Unity F9 local session JSON file found on this PC for this session yet."]]

    content_types = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
        '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
        '<Default Extension="xml" ContentType="application/xml"/>'
        '<Override PartName="/xl/workbook.xml" '
        'ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>'
        '<Override PartName="/xl/styles.xml" '
        'ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>'
        '<Override PartName="/xl/worksheets/sheet1.xml" '
        'ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>'
        '<Override PartName="/xl/worksheets/sheet2.xml" '
        'ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>'
        '<Override PartName="/xl/worksheets/sheet3.xml" '
        'ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>'
        "</Types>"
    )
    root_rels = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        '<Relationship Id="rId1" '
        'Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" '
        'Target="xl/workbook.xml"/>'
        "</Relationships>"
    )
    workbook_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" '
        'xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">'
        "<sheets>"
        '<sheet name="F9_Log_Summary" sheetId="1" r:id="rId1"/>'
        '<sheet name="F9_Events" sheetId="2" r:id="rId2"/>'
        '<sheet name="F9_Trajectory" sheetId="3" r:id="rId3"/>'
        "</sheets></workbook>"
    )
    wb_rels = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>'
        '<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>'
        '<Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet3.xml"/>'
        '<Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>'
        "</Relationships>"
    )
    styles_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">'
        '<fonts count="2">'
        '<font><sz val="11"/><name val="Calibri"/></font>'
        '<font><b/><sz val="11"/><name val="Calibri"/></font>'
        '</fonts>'
        '<fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>'
        '<borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>'
        '<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>'
        '<cellXfs count="2">'
        '<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>'
        '<xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/>'
        '</cellXfs></styleSheet>'
    )

    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("[Content_Types].xml", content_types)
        zf.writestr("_rels/.rels", root_rels)
        zf.writestr("xl/workbook.xml", workbook_xml)
        zf.writestr("xl/_rels/workbook.xml.rels", wb_rels)
        zf.writestr("xl/styles.xml", styles_xml)
        zf.writestr("xl/worksheets/sheet1.xml", _sheet_xml(log_summary_rows))
        zf.writestr("xl/worksheets/sheet2.xml", _sheet_xml(ev_rows))
        zf.writestr("xl/worksheets/sheet3.xml", _sheet_xml(traj_rows))
    return buf.getvalue()
