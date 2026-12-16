"""Tests for L3: optional tumour and cyst exclusion in package_builder."""

from __future__ import annotations

from pathlib import Path
import sys

import numpy as np
import pytest

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from core.meshing import KITS23_LABELS
from core.package_builder import build_patient_model_package, validate_package_metadata
from core.volume import Volume


def _make_pair_with_tumor_and_cyst() -> tuple[Volume, Volume]:
    shape = (80, 48, 64)
    ct = np.full(shape, -100.0, dtype=np.float32)
    mask = np.zeros(shape, dtype=np.int32)
    zz, yy, xx = np.ogrid[:80, :48, :64]
    kl = (((xx - 46) / 10.0) ** 2 + ((yy - 24) / 12.0) ** 2 + ((zz - 50) / 18.0) ** 2) <= 1.0
    kr = (((xx - 18) / 10.0) ** 2 + ((yy - 24) / 12.0) ** 2 + ((zz - 50) / 18.0) ** 2) <= 1.0
    tum = (((xx - 48) / 3.0) ** 2 + ((yy - 28) / 3.0) ** 2 + ((zz - 52) / 3.0) ** 2) <= 1.0
    cys = (((xx - 16) / 3.0) ** 2 + ((yy - 20) / 3.0) ** 2 + ((zz - 48) / 3.0) ** 2) <= 1.0
    ct[kl | kr] = 45.0
    mask[kl | kr] = 1
    mask[tum] = 2
    mask[cys] = 3
    return (
        Volume(array=ct, spacing=(2.0, 2.0, 2.0), origin=(0.0, 0.0, 0.0), direction=np.eye(3), modality="CT"),
        Volume(array=mask, spacing=(2.0, 2.0, 2.0), origin=(0.0, 0.0, 0.0), direction=np.eye(3), modality="SEG"),
    )


@pytest.mark.parametrize(
    ("include_tumor", "include_cyst", "expected_absent", "expected_present"),
    [
        (False, True, {"tumor"}, {"kidney_left", "kidney_right", "cyst"}),
        (True, False, {"cyst"}, {"kidney_left", "kidney_right", "tumor"}),
        (False, False, {"tumor", "cyst"}, {"kidney_left", "kidney_right"}),
    ],
)
def test_operator_excludes_tumor_or_cyst_and_validates(
    tmp_path: Path,
    include_tumor: bool,
    include_cyst: bool,
    expected_absent: set[str],
    expected_present: set[str],
) -> None:
    vol, mask = _make_pair_with_tumor_and_cyst()
    out_dir = tmp_path / f"t_{include_tumor}_c_{include_cyst}"
    res = build_patient_model_package(
        volume=vol,
        labelmap_volume=mask,
        label_names=KITS23_LABELS,
        out_dir=out_dir,
        patient_id="ST-L3",
        study_id="STUDY-L3-001",
        source_description="L3 pathology exclusion test",
        provenance_for_labels="expert_annotation",
        insert_synthetic_stone=True,
        add_generic_centerlines=True,
        smoothing_iters=2,
        decimate_ratio=0.0,
        include_tumor=include_tumor,
        include_cyst=include_cyst,
    )
    meta = res["metadata"]
    assert validate_package_metadata(meta) == []

    struct_ids = {s["id"] for s in meta["structures"]}
    assert expected_present <= struct_ids
    assert struct_ids.isdisjoint(expected_absent)

    for absent in expected_absent:
        assert not (out_dir / f"{absent}.glb").exists()
        assert any("excluded by operator" in n.lower() and absent in n.lower() for n in meta["alignment_notices"])
        assert any("excluded by operator" in l.lower() and absent in l.lower() for l in meta["limitations"])
        assert any(na["type"] == absent and "excluded by operator" in na["reason"].lower() for na in meta["not_available"])
