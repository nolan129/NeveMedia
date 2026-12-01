import importlib.metadata
from pathlib import Path
import re
import sys
import unittest
from unittest.mock import patch

from neve_ai.runtime import REQUIRED_PACKAGES, probe_runtime


class RuntimeProbeTests(unittest.TestCase):
    def test_required_packages_match_requirements(self):
        lines = (Path(__file__).parents[1] / "requirements.txt").read_text().splitlines()
        # CUDA DLL wheels are platform-specific; their usability is CUDA health,
        # not a core package requirement for the CPU engine.
        names = {re.split(r"[=<>!~;\[]", line.strip(), maxsplit=1)[0]
                 for line in lines if line.strip() and not line.startswith("#")}
        core = {name for name in names if not name.startswith("nvidia-")}
        self.assertEqual(core, set(REQUIRED_PACKAGES))
        self.assertEqual(len(REQUIRED_PACKAGES), len(set(REQUIRED_PACKAGES)))

    def probe(self, missing=()):
        def version(name):
            if name in missing:
                raise importlib.metadata.PackageNotFoundError(name)
            return "1.2.3"
        with patch("neve_ai.runtime.importlib.metadata.version", side_effect=version), \
                patch("neve_ai.runtime.configure_cuda"), \
                patch("neve_ai.runtime.gpu_info", return_value=(None, None, None)), \
                patch.dict(sys.modules, {"ctranslate2": None}):
            return probe_runtime()

    def test_versions_are_metadata_and_no_missing_packages(self):
        info = self.probe()
        self.assertEqual({name: "1.2.3" for name in REQUIRED_PACKAGES}, info["packages"])
        self.assertEqual([], info["missingPackages"])
        self.assertEqual("1.2.3", info["fasterWhisper"])

    def test_missing_packages_are_named_without_importing_them(self):
        info = self.probe(("jinja2", "transformers"))
        self.assertEqual(["transformers", "jinja2"], info["missingPackages"])
        self.assertNotIn("jinja2", info["packages"])
        self.assertNotIn("transformers", info["packages"])

    def test_all_packages_missing_still_reports_runtime(self):
        info = self.probe(REQUIRED_PACKAGES)
        self.assertEqual({}, info["packages"])
        self.assertEqual(list(REQUIRED_PACKAGES), info["missingPackages"])
        self.assertFalse(info["cudaAvailable"])
        self.assertTrue(info["pythonVersion"])
