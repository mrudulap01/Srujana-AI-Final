"""Simulation metrics (SRS FR-069) computed from recorded events. Pure Python - no web framework needed.

These are DESCRIPTIVE counts and sums of what the simulator recorded. They are NOT validated clinical
outcomes or surgical-competence scores (SRS 5.13). Event-parameter keys below are a PROPOSAL to Member 4:
  laser_activation   : configured_energy_j, frequency_hz, pulse_duration_ms, fibre_diameter_um, target_stone_id
  laser_deactivation : pulse_count, delivered_energy_j
  fragment_generation: fragment_id, volume_mm3, parent_id (optional), fragment_count (optional)
  fragment_retrieval : fragment_id, volume_mm3
Positions are Unity world metres (Contract 2)."""
from __future__ import annotations

import math

DISCLAIMER = ("Descriptive simulation metrics only. Not a validated clinical outcome or a measure of surgical "
              "competence. Fragmentation/physics models are uncalibrated unless stated otherwise.")

EVENT_TYPES = (
    "instrument_insertion", "instrument_withdrawal", "instrument_rotation", "tip_articulation", "collision",
    "laser_activation", "laser_deactivation", "fragment_generation", "basket_opening", "basket_closing",
    "fragment_capture", "fragment_retrieval",
)


def _num(x, default=0.0):
    try:
        v = float(x)
        return v if math.isfinite(v) else default
    except (TypeError, ValueError):
        return default


def compute_metrics(events: list[dict], started=None, ended=None, initial_stone_volume_mm3=None) -> dict:
    """events: dicts with event_type, timestamp (datetime), instrument_id, position, parameters."""
    ev = sorted(events, key=lambda e: e["timestamp"])
    m: dict = {"event_count": len(ev)}
    t0 = started or (ev[0]["timestamp"] if ev else None)
    t1 = ended or (ev[-1]["timestamp"] if ev else None)
    m["total_duration_s"] = round((t1 - t0).total_seconds(), 3) if t0 and t1 else None
    counts: dict = {}
    for e in ev:
        counts[e["event_type"]] = counts.get(e["event_type"], 0) + 1
    m["event_counts"] = counts
    m["collision_count"] = counts.get("collision", 0)

    # path length per instrument from sampled positions (lower bound: straight lines between events)
    last: dict = {}
    path_m = 0.0
    for e in ev:
        pos, iid = e.get("position"), e.get("instrument_id")
        if pos and iid:
            if iid in last:
                path_m += math.dist(last[iid], pos)
            last[iid] = pos
    m["instrument_path_length_mm"] = round(path_m * 1000.0, 2)
    m["instrument_path_note"] = "sum of straight segments between recorded events (lower bound of true path)"

    # laser
    active_since, active_cfg, active_s, energy_j, pulses, activations = None, 0.0, 0.0, 0.0, 0, 0
    for e in ev:
        p = e.get("parameters") or {}
        if e["event_type"] == "laser_activation":
            activations += 1
            active_since = e["timestamp"]
            active_cfg = _num(p.get("configured_energy_j"))   # remembered for the fallback below
        elif e["event_type"] == "laser_deactivation":
            if active_since is not None:
                active_s += (e["timestamp"] - active_since).total_seconds()
                active_since = None
            n = int(_num(p.get("pulse_count")))
            pulses += n
            energy_j += _num(p.get("delivered_energy_j"), active_cfg * n)
    m["laser_activation_count"] = activations
    m["laser_active_duration_s"] = round(active_s, 3)
    m["laser_pulse_count"] = pulses
    m["laser_delivered_energy_j"] = round(energy_j, 3)
    m["laser_left_active_at_end"] = active_since is not None

    # fragments: a fragment is "live" from generation until retrieval, or until it is split (parent_id)
    live, vol = set(), {}
    generated = retrieved = 0
    retrieved_vol = 0.0
    for e in ev:
        p = e.get("parameters") or {}
        fid = p.get("fragment_id")
        if e["event_type"] == "fragment_generation":
            generated += int(_num(p.get("fragment_count"), 1)) if fid is None else 1
            if fid is not None:
                live.add(fid)
                vol[fid] = _num(p.get("volume_mm3"), float("nan"))
            if p.get("parent_id") in live:
                live.discard(p["parent_id"])
        elif e["event_type"] == "fragment_retrieval":
            retrieved += 1
            retrieved_vol += _num(p.get("volume_mm3"), 0.0 if fid not in vol or math.isnan(vol[fid]) else vol[fid])
            live.discard(fid)
    m["fragment_count_generated"] = generated
    m["fragments_retrieved"] = retrieved
    m["retrieved_volume_mm3"] = round(retrieved_vol, 3)
    resid = [vol[f] for f in live if f in vol]
    known = all(not math.isnan(v) for v in resid)
    m["residual_fragment_volume_mm3"] = round(sum(resid), 3) if live and known else (0.0 if not live and generated else None)
    m["residual_fragment_count"] = len(live)
    if initial_stone_volume_mm3 is not None:
        m["initial_stone_volume_mm3"] = round(float(initial_stone_volume_mm3), 3)
    m["disclaimer"] = DISCLAIMER
    return m
