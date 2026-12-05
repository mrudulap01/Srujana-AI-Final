import json
import os
import subprocess
import sys

import pytest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
sys.path.insert(0, ROOT)

from surgitwin_recon import pipeline  # noqa: E402


@pytest.fixture(scope="session")
def case(tmp_path_factory):
    d = str(tmp_path_factory.mktemp("case") / "syn")
    subprocess.check_call([sys.executable, os.path.join(ROOT, "tools", "make_synthetic_case.py"), "--out", d],
                          stdout=subprocess.DEVNULL)
    return d


@pytest.fixture(scope="session")
def package(case, tmp_path_factory):
    out = str(tmp_path_factory.mktemp("pkg") / "patient_model_TEST")
    meta = pipeline.run(case, out)
    return out, meta


@pytest.fixture(scope="session")
def truth(case):
    return json.load(open(os.path.join(case, "gt", "ground_truth.json")))


