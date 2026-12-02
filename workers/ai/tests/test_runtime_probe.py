import importlib.metadata
from pathlib import Path
import re
import sys
import unittest
from unittest.mock import patch

from neve_ai.runtime import probe_runtime, runtime_requirements, version_matches


class RuntimeProbeTests(unittest.TestCase):
    def test_required_packages_match_requirements(self):
        lines = (Path(__file__).parents[1] / "requirements.txt").read_text().splitlines()
        names = {re.split(r"[=<>!~;\[]", line.strip(), maxsplit=1)[0]
                 for line in lines if line.strip() and not line.startswith("#")
                 and (";" not in line or sys.platform == "win32")}
        self.assertEqual(names, set(runtime_requirements()))

    def probe(self, missing=(), versions=None):
        expected = runtime_requirements()
        def version(name):
            if name in missing:
                raise importlib.metadata.PackageNotFoundError(name)
            return (versions or {}).get(name, expected[name][2:])
        with patch("neve_ai.runtime.importlib.metadata.version", side_effect=version), \
                patch("neve_ai.runtime.configure_cuda"), \
                patch("neve_ai.runtime.gpu_info", return_value=(None, None, None)), \
                patch.dict(sys.modules, {"ctranslate2": None}):
            return probe_runtime()

    def test_versions_are_metadata_and_no_missing_packages(self):
        info = self.probe()
        expected = runtime_requirements()
        self.assertEqual({name: pin[2:] for name, pin in expected.items()}, info["packages"])
        self.assertEqual(expected, info["packageRequirements"])
        self.assertEqual([], info["missingPackages"])
        self.assertEqual([], info["outdatedPackages"])
        self.assertEqual(expected["faster-whisper"][2:], info["fasterWhisper"])

    def test_missing_packages_are_named_without_importing_them(self):
        info = self.probe(("jinja2", "transformers"))
        self.assertEqual(["transformers", "jinja2"], info["missingPackages"])
        self.assertNotIn("jinja2", info["packages"])
        self.assertNotIn("transformers", info["packages"])

    def test_all_packages_missing_still_reports_runtime(self):
        requirements = runtime_requirements()
        info = self.probe(requirements)
        self.assertEqual({}, info["packages"])
        self.assertEqual(list(requirements), info["missingPackages"])
        self.assertEqual([], info["outdatedPackages"])
        self.assertFalse(info["cudaAvailable"])
        self.assertTrue(info["pythonVersion"])

    def test_wrong_versions_and_missing_are_separate_with_exact_pins(self):
        info = self.probe(("jinja2",), {"transformers": "5.0.0", "av": "99.0"})
        self.assertEqual(["jinja2"], info["missingPackages"])
        self.assertEqual("==3.1.6", info["packageRequirements"]["jinja2"])
        self.assertEqual([
            dict(name="av", requiredVersion="==16.0.1", installedVersion="99.0"),
            dict(name="transformers", requiredVersion="==5.24.1", installedVersion="5.0.0"),
        ], info["outdatedPackages"])

    def test_requirement_parser_reads_all_shipped_files_and_platform_marker(self):
        import tempfile
        with tempfile.TemporaryDirectory() as root:
            runtime_file = Path(root) / "neve_ai" / "runtime.py"
            (Path(root) / "requirements.txt").write_text("# pins\nav==16.0.1\n")
            (Path(root) / "requirements-extra.txt").write_text(
                "jinja2>=3.1.6 # template\nnvidia-cublas-cu12==12.9.2.10; sys_platform == 'win32'\n")
            with patch("neve_ai.runtime.__file__", str(runtime_file)):
                with patch("neve_ai.runtime.sys.platform", "win32"):
                    self.assertEqual({"av": "==16.0.1", "jinja2": ">=3.1.6",
                                      "nvidia-cublas-cu12": "==12.9.2.10"}, runtime_requirements())
                with patch("neve_ai.runtime.sys.platform", "linux"):
                    self.assertNotIn("nvidia-cublas-cu12", runtime_requirements())
                (Path(root) / "requirements-extra.txt").write_text("av~=16.0\n")
                with self.assertRaisesRegex(ValueError, "Unsupported runtime requirement"):
                    runtime_requirements()

    def test_version_comparison_is_numeric_and_handles_wheel_versions(self):
        for installed, pin, ok in [
            ("3.1.6", "==3.1.6", True), ("3.1.7", "==3.1.6", False),
            ("3.1.6.0", "==3.1.6", True), ("3.1.6+cu128", "==3.1.6", True),
            ("3.10", ">=3.9", True), ("3.9", ">=3.10", False),
            ("3.1.6", ">=3.1.6", True), ("3.1.5", ">=3.1.6", False),
            ("3.1.6rc1", "==3.1.6", False), ("3.1.6.dev1", ">=3.1.6", False),
            ("3.1.6.post1", "==3.1.6", False), ("3.1.6.post1", ">=3.1.6", True),
            ("broken", ">=3.1.6", False),
        ]:
            with self.subTest(installed=installed, pin=pin):
                self.assertEqual(ok, version_matches(installed, pin))

    def test_probe_uses_minimum_constraint_from_manifest(self):
        with patch("neve_ai.runtime.runtime_requirements", return_value={"ctranslate2": ">=4.9.1", "faster-whisper": ">=1.2.1"}):
            self.assertEqual([], self.probe(versions={"ctranslate2": "4.10.0"})["outdatedPackages"])
            info = self.probe(versions={"ctranslate2": "4.9.0"})
            self.assertEqual(">=4.9.1", info["outdatedPackages"][0]["requiredVersion"])
