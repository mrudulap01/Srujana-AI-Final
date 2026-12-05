"""Stone property ESTIMATES from CT brightness (HU).

A CT scan is grayscale and measures X-ray attenuation, not colour or weight. So colour and mass here are
estimates built from a lookup table. The table below is a starting point from commonly cited, heavily overlapping
HU ranges - a urologist must review/replace it before anyone relies on it. Edit TABLE, nothing else needs to change.

Mass: 1 mm^3 x 1 g/cm^3 = 1 mg, so mass_mg = volume_mm3 * density_g_cm3.
Small stones (a few voxels) have their brightness averaged down by partial-volume blur, so max HU is used for the
category rather than mean HU, and confidence is lowered for small stones.
"""

# (upper bound of max HU, category, assumed density g/cm3, RGBA colour 0..1)
TABLE = [
    (550, "uric_acid_like", 1.6, [0.86, 0.62, 0.25, 1.0]),                   # yellow-orange
    (900, "struvite_or_cystine_like", 1.8, [0.90, 0.85, 0.65, 1.0]),         # pale cream-yellow
    (1500, "calcium_phosphate_or_oxalate_dihydrate_like", 2.0, [0.80, 0.68, 0.45, 1.0]),  # tan
    (10**9, "dense_calcium_oxalate_monohydrate_like", 2.2, [0.36, 0.25, 0.17, 1.0]),      # dark brown
]
SMALL_STONE_MM3 = 30.0   # below this, partial volume dominates -> low confidence
NOTE = ("Estimated from CT brightness using an editable lookup table (stone_props.TABLE). Not measured; "
        "colour cannot be obtained from a grayscale CT. Needs urologist review / lab analysis.")


def estimate(volume_mm3: float, mean_hu: float, max_hu: float, contrast_phase: str | None = None) -> dict:
    """Return estimates + a private '_rgba' key (popped by the caller before JSON export)."""
    for upper, cat, dens, rgba in TABLE:
        if max_hu < upper:
            break
    confidence = "low"
    reasons = ["HU ranges of different stone types overlap"]
    if volume_mm3 < SMALL_STONE_MM3:
        reasons.append("small stone: brightness is blurred by partial-volume effect")
    if contrast_phase not in (None, "non_contrast", "unknown"):
        reasons.append(f"scan has contrast ({contrast_phase}): brightness may be contaminated")
    return {
        "composition_estimate": cat,
        "assumed_density_g_cm3": dens,
        "estimated_mass_mg": round(volume_mm3 * dens, 2),
        "estimated_colour_rgba": rgba,
        "estimate_confidence": confidence,
        "estimate_caveats": reasons,
        "estimate_note": NOTE,
        "_rgba": rgba,
    }
