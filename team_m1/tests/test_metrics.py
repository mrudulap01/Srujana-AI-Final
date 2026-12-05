import datetime as dt
import sys, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "backend"))
from app.metrics import compute_metrics, EVENT_TYPES  # noqa: E402

T = dt.datetime(2026, 11, 15, 10, 0, 0, tzinfo=dt.timezone.utc)


def ev(sec, typ, iid=None, pos=None, **params):
    return dict(event_type=typ, timestamp=T + dt.timedelta(seconds=sec), instrument_id=iid, position=pos, parameters=params)


def test_full_session_metrics():
    events = [
        ev(0, "instrument_insertion", "SCOPE-1", [0, 0, 0]),
        ev(10, "instrument_rotation", "SCOPE-1", [0, 0, 0.1]),          # 0.1 m = 100 mm
        ev(12, "collision", "SCOPE-1", [0, 0, 0.1]),
        ev(20, "laser_activation", "LASER-1", [0, 0, 0.1], configured_energy_j=1.0),
        ev(25, "laser_deactivation", "LASER-1", [0, 0, 0.1], pulse_count=50, delivered_energy_j=48.0),
        ev(26, "fragment_generation", None, None, fragment_id="F1", volume_mm3=30.0),
        ev(26.1, "fragment_generation", None, None, fragment_id="F2", volume_mm3=20.0, parent_id="F0"),
        ev(26.2, "fragment_generation", None, None, fragment_id="F3", volume_mm3=10.0),
        ev(40, "fragment_retrieval", "BASKET-1", None, fragment_id="F1", volume_mm3=30.0),
    ]
    m = compute_metrics(events)
    assert m["total_duration_s"] == 40.0
    assert m["collision_count"] == 1
    assert abs(m["instrument_path_length_mm"] - 100.0) < 1e-6
    assert m["laser_activation_count"] == 1 and m["laser_active_duration_s"] == 5.0
    assert m["laser_pulse_count"] == 50 and m["laser_delivered_energy_j"] == 48.0
    assert m["fragment_count_generated"] == 3 and m["fragments_retrieved"] == 1
    assert m["retrieved_volume_mm3"] == 30.0
    assert m["residual_fragment_count"] == 2 and m["residual_fragment_volume_mm3"] == 30.0
    assert "Not a validated clinical outcome" in m["disclaimer"]


def test_split_parent_removed_from_residual():
    events = [ev(0, "fragment_generation", None, None, fragment_id="P", volume_mm3=100.0),
              ev(5, "fragment_generation", None, None, fragment_id="C1", volume_mm3=40.0, parent_id="P"),
              ev(5, "fragment_generation", None, None, fragment_id="C2", volume_mm3=55.0, parent_id="P")]
    m = compute_metrics(events)
    assert m["residual_fragment_count"] == 2 and m["residual_fragment_volume_mm3"] == 95.0


def test_energy_fallback_and_unknown_volumes_and_empty():
    m = compute_metrics([ev(0, "laser_activation", "L", None, configured_energy_j=0.5),
                         ev(2, "laser_deactivation", "L", None, pulse_count=10)])
    assert m["laser_delivered_energy_j"] == 5.0  # fallback: configured * pulses
    m = compute_metrics([ev(0, "fragment_generation", None, None, fragment_id="A")])  # no volume given
    assert m["residual_fragment_volume_mm3"] is None  # unknown, NOT 0
    e = compute_metrics([])
    assert e["event_count"] == 0 and e["total_duration_s"] is None


def test_laser_left_on_flagged_and_event_types_match_pdf():
    m = compute_metrics([ev(0, "laser_activation", "L", None)])
    assert m["laser_left_active_at_end"] is True
    assert len(EVENT_TYPES) == 12 and "fragment_retrieval" in EVENT_TYPES
