"""PDF report generator using fpdf2 for SurgiTwin sessions."""

from __future__ import annotations

from pathlib import Path
from typing import Any, Sequence

from fpdf import FPDF
from fpdf.enums import XPos, YPos

from backend.models import ModelPackage, Patient, SessionEvent, SessionRecord, Study
from backend.seed import iter_metadata_structures, metadata_has_synthetic


def _ascii(text: Any) -> str:
    """Normalize text for built-in core PDF fonts (latin-1 safe)."""
    s = str(text)
    replacements = {
        "\u2013": "-",
        "\u2014": "--",
        "\u2192": "->",
        "\u00b2": "^2",
        "\u00b3": "^3",
        "\u00d7": "x",
    }
    for src, dst in replacements.items():
        s = s.replace(src, dst)
    return s.encode("latin-1", errors="replace").decode("latin-1")


def generate_session_pdf_report(
    out_path: str | Path,
    title: str,
    patient: Patient,
    study: Study,
    model_pkg: ModelPackage,
    model_metadata: dict[str, Any],
    session: SessionRecord,
    events: Sequence[SessionEvent],
) -> Path:
    """Generate a structured PDF report with patient info, model info + synthetic disclaimer, and timeline."""
    pdf_path = Path(out_path)
    pdf_path.parent.mkdir(parents=True, exist_ok=True)

    pdf = FPDF()
    pdf.set_auto_page_break(auto=True, margin=15)
    pdf.add_page()

    # Header
    pdf.set_fill_color(10, 17, 40)
    pdf.set_text_color(255, 255, 255)
    pdf.set_font("Helvetica", "B", 15)
    pdf.cell(0, 12, _ascii(title), new_x=XPos.LMARGIN, new_y=YPos.NEXT, fill=True)
    pdf.ln(3)

    pdf.set_text_color(30, 41, 59)
    pdf.set_font("Helvetica", "I", 9)
    pdf.cell(
        0,
        6,
        _ascii("Research prototype - not for clinical use. Real CT stone detection is NOT verified."),
        new_x=XPos.LMARGIN,
        new_y=YPos.NEXT,
    )
    pdf.ln(3)

    # Section 1: Patient Information
    pdf.set_font("Helvetica", "B", 12)
    pdf.set_text_color(31, 111, 235)
    pdf.cell(0, 8, "1. Patient Information", new_x=XPos.LMARGIN, new_y=YPos.NEXT)
    pdf.set_text_color(15, 23, 42)
    pdf.set_font("Helvetica", "", 10)
    patient_lines = [
        f"Patient ID (External): {patient.external_id} (Demo: {'Yes' if patient.is_demo else 'No'})",
        f"Display Name: {patient.display_name}",
        f"Age / Sex: {patient.age if patient.age is not None else 'N/A'} / {patient.sex or 'N/A'}",
        f"Clinical Notes: {patient.clinical_notes or 'None'}",
        f"Study UID: {study.study_uid} | Format: {study.source_format} | Orientation: {study.orientation_code}",
        f"Dimensions (z,y,x): {study.dimensions_zyx} | Voxel Spacing (mm): {study.voxel_spacing_mm}",
    ]
    for line in patient_lines:
        pdf.set_x(pdf.l_margin)
        pdf.multi_cell(0, 6, _ascii(line), new_x=XPos.LMARGIN, new_y=YPos.NEXT)
    pdf.ln(3)

    # Section 2: 3D Model Information & Synthetic-Stone Disclaimer
    pdf.set_font("Helvetica", "B", 12)
    pdf.set_text_color(31, 111, 235)
    pdf.cell(0, 8, "2. 3D Anatomical Model Information", new_x=XPos.LMARGIN, new_y=YPos.NEXT)
    pdf.set_text_color(15, 23, 42)
    pdf.set_font("Helvetica", "", 10)
    src_ds = model_metadata.get("source_dataset") or model_metadata.get("source_ct") or {}
    coord_conv = model_metadata.get("coordinate_convention") or {}
    coord_sys = model_metadata.get("coordinate_system") or {}
    units_disp = coord_sys.get("units") or model_metadata.get("units", model_pkg.units)
    dataset_disp = src_ds.get("name") or model_metadata.get("study_id") or src_ds.get("volume_file", "N/A")
    exported_disp = coord_sys.get("glb_axes") or coord_conv.get("exported", model_pkg.coordinate_convention)
    pdf.set_x(pdf.l_margin)
    pdf.multi_cell(
        0,
        6,
        _ascii(
            f"Model Name: {model_pkg.name} | Units: {units_disp} | "
            f"Dataset: {dataset_disp}"
        ),
        new_x=XPos.LMARGIN,
        new_y=YPos.NEXT,
    )
    pdf.set_x(pdf.l_margin)
    pdf.multi_cell(
        0,
        6,
        _ascii(f"Exported Convention: {exported_disp}"),
        new_x=XPos.LMARGIN,
        new_y=YPos.NEXT,
    )
    pdf.ln(2)

    struct_rows = iter_metadata_structures(model_metadata)
    has_synthetic = metadata_has_synthetic(model_metadata)
    if has_synthetic or model_pkg.has_synthetic_structures:
        pdf.set_fill_color(254, 243, 199)
        pdf.set_text_color(146, 64, 14)
        pdf.set_font("Helvetica", "B", 10)
        pdf.set_x(pdf.l_margin)
        pdf.multi_cell(
            0,
            6,
            _ascii(
                "SYNTHETIC STONE DISCLAIMER: stone_001 is SYNTHETIC - inserted for simulation testing, "
                "not a patient finding. Neither KiTS23 nor this system performs verified kidney stone detection."
            ),
            border=1,
            fill=True,
            new_x=XPos.LMARGIN,
            new_y=YPos.NEXT,
        )
        pdf.ln(2)

    pdf.set_text_color(15, 23, 42)
    pdf.set_font("Helvetica", "B", 9)
    pdf.cell(34, 7, "Structure", border=1)
    pdf.cell(22, 7, "Vol (mL)", border=1)
    pdf.cell(22, 7, "Watertight", border=1)
    pdf.cell(42, 7, "BBox (m)", border=1)
    pdf.cell(70, 7, "Provenance", border=1, new_x=XPos.LMARGIN, new_y=YPos.NEXT)

    pdf.set_font("Helvetica", "", 8)
    for sdata in struct_rows:
        sname = sdata["id"]
        bbox_str = "x".join(f"{x:.3f}" for x in sdata.get("bbox_size_m", []))
        prov = str(sdata.get("provenance", "N/A"))
        if len(prov) > 42:
            prov = prov[:39] + "..."
        pdf.cell(34, 6, _ascii(sname), border=1)
        pdf.cell(22, 6, _ascii(sdata.get("volume_ml", "N/A")), border=1)
        pdf.cell(22, 6, _ascii("Yes" if sdata.get("watertight") else "No"), border=1)
        pdf.cell(42, 6, _ascii(bbox_str), border=1)
        pdf.cell(70, 6, _ascii(prov), border=1, new_x=XPos.LMARGIN, new_y=YPos.NEXT)
    pdf.ln(4)

    # Section 3: Session Event Timeline
    pdf.set_font("Helvetica", "B", 12)
    pdf.set_text_color(31, 111, 235)
    pdf.cell(
        0,
        8,
        _ascii(f"3. Session Event Timeline (Session #{session.id} - {session.operator_name})"),
        new_x=XPos.LMARGIN,
        new_y=YPos.NEXT,
    )
    pdf.set_text_color(15, 23, 42)
    pdf.set_font("Helvetica", "", 9)
    if not events:
        pdf.cell(0, 6, "No session events recorded.", new_x=XPos.LMARGIN, new_y=YPos.NEXT)
    else:
        for idx, ev in enumerate(events, start=1):
            ts = ev.timestamp.isoformat() if hasattr(ev.timestamp, "isoformat") else str(ev.timestamp)
            struct_part = f" | structure={ev.structure_name}" if ev.structure_name else ""
            payload_part = f" | payload={ev.payload}" if ev.payload else ""
            pdf.set_x(pdf.l_margin)
            pdf.multi_cell(
                0,
                5,
                _ascii(f"{idx}. [{ts}] {ev.event_type}{struct_part}{payload_part}"),
                new_x=XPos.LMARGIN,
                new_y=YPos.NEXT,
            )

    pdf.output(str(pdf_path))
    return pdf_path
