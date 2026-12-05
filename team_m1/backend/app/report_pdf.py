"""Printable PDF for a simulation report (SRS 10.3). Needs reportlab; content comes from metrics.compute_metrics."""
from __future__ import annotations

import io
from xml.sax.saxutils import escape

ROWS = [
    ("Total duration (s)", "total_duration_s"), ("Recorded events", "event_count"), ("Collisions", "collision_count"),
    ("Instrument path length (mm, lower bound)", "instrument_path_length_mm"),
    ("Laser activations", "laser_activation_count"), ("Laser active time (s)", "laser_active_duration_s"),
    ("Laser pulses", "laser_pulse_count"), ("Delivered energy (J)", "laser_delivered_energy_j"),
    ("Fragments generated", "fragment_count_generated"), ("Fragments retrieved", "fragments_retrieved"),
    ("Retrieved volume (mm3)", "retrieved_volume_mm3"), ("Residual fragments", "residual_fragment_count"),
    ("Residual fragment volume (mm3)", "residual_fragment_volume_mm3"),
    ("Initial stone volume (mm3)", "initial_stone_volume_mm3"),
]


def build_pdf(report: dict) -> bytes:
    from reportlab.lib import colors
    from reportlab.lib.pagesizes import A4
    from reportlab.lib.styles import getSampleStyleSheet
    from reportlab.platypus import Paragraph, SimpleDocTemplate, Spacer, Table, TableStyle
    s, st = report["summary"], getSampleStyleSheet()
    buf = io.BytesIO()
    doc = SimpleDocTemplate(buf, pagesize=A4, title=f"SurgiTwin report {report['report_id']}")
    P = lambda t, style="BodyText": Paragraph(escape(str(t)), st[style])
    out = [P("SurgiTwin - Simulation Report", "Title"),
           P(f"Report {report['report_id']}  |  Session {report['session_id']}  |  Procedure {report['procedure']}"),
           P(f"Patient (pseudonym) {report['patient_id']}  |  Study {report['study_id']}  |  Session status {s.get('session_status', '-')}"),
           P(f"Generated (UTC) {report['created_utc']}"), Spacer(1, 12)]
    if s.get("data_warning"):
        out += [P("WARNING: " + s["data_warning"], "Heading3")]
    data = [["Metric", "Value"]] + [[label, "n/a" if s.get(k) is None else str(s[k])] for label, k in ROWS if k in s]
    t = Table(data, colWidths=[300, 150])
    t.setStyle(TableStyle([("BACKGROUND", (0, 0), (-1, 0), colors.lightgrey), ("GRID", (0, 0), (-1, -1), 0.4, colors.grey),
                           ("FONTSIZE", (0, 0), (-1, -1), 9)]))
    out += [t, Spacer(1, 12), P("Event counts", "Heading3"),
            P(", ".join(f"{k}: {v}" for k, v in sorted(s.get("event_counts", {}).items())) or "none"),
            Spacer(1, 12), P("Important", "Heading3"), P(s.get("disclaimer", ""))]
    doc.build(out)
    return buf.getvalue()
