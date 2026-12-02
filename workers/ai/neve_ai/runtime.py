"""Runtime inspection, without loading weights or starting network services."""

import importlib.metadata
import os
from pathlib import Path
import re
import site
import subprocess
import sys

_dll_handles = []
_dll_paths = set()


def configure_cuda():
    for root in site.getsitepackages():
        for path in Path(root).glob("nvidia/*/bin"):
            name = str(path.resolve())
            if name in _dll_paths:
                continue
            if hasattr(os, "add_dll_directory"):
                _dll_handles.append(os.add_dll_directory(name))
            os.environ["PATH"] = name + os.pathsep + os.environ.get("PATH", "")
            _dll_paths.add(name)


def version(distribution):
    try:
        return importlib.metadata.version(distribution)
    except importlib.metadata.PackageNotFoundError:
        return None


def gpu_info():
    try:
        result = subprocess.run(
            ["nvidia-smi", "--query-gpu=name,memory.total,memory.used", "--format=csv,noheader,nounits"],
            capture_output=True, text=True, timeout=3, check=True,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        name, total, used = result.stdout.splitlines()[0].rsplit(",", 2)
        return name.strip(), int(total), int(used)
    except (OSError, subprocess.SubprocessError, ValueError, IndexError):
        return None, None, None


def runtime_requirements():
    """Read the app's shipped pins, not a second hard-coded package/version list.

    Only stable numeric ==/>= pins and the Windows marker used by this manifest
    are accepted. Fail visibly if a future manifest needs a richer pip grammar.
    NVIDIA DLL wheels are reported too; CPU consumers do not require them.
    """
    requirements = {}
    for path in sorted(Path(__file__).parents[1].glob("requirements*.txt")):
        for raw in path.read_text(encoding="utf-8").splitlines():
            line = raw.split("#", 1)[0].strip()
            if not line:
                continue
            pin, _, marker = line.partition(";")
            if marker.strip() and marker.strip() not in (
                    "sys_platform == 'win32'", 'sys_platform == "win32"'):
                raise ValueError(f"Unsupported runtime requirement marker: {line}")
            if marker.strip() and sys.platform != "win32":
                continue
            match = re.fullmatch(r"([\w.-]+)\s*(==|>=)\s*(\d+(?:\.\d+)*)\s*", pin)
            if not match:
                raise ValueError(f"Unsupported runtime requirement: {line}")
            name, operator, required = match.groups()
            constraint = operator + required
            if name in requirements and requirements[name] != constraint:
                raise ValueError(f"Conflicting runtime requirement: {name}")
            requirements[name] = constraint
    if not requirements:
        raise ValueError("Missing runtime requirements*.txt")
    return requirements


def version_matches(installed, constraint):
    """Compare installed metadata to this manifest's stable numeric pins.

    Release zero padding and local wheel suffixes follow PEP 440. Pre/dev
    releases are not eligible for stable pins; post releases satisfy >= only.
    Invalid metadata fails closed instead of lexicographic version comparison.
    """
    match = re.fullmatch(
        r"v?(\d+(?:\.\d+)*)(?:(?:post|\.post|[-_]post|-)\d+)?(?:\+[\w.-]+)?",
        installed, re.IGNORECASE)
    if not match:
        return False
    actual = tuple(map(int, match[1].split(".")))
    required = tuple(map(int, constraint[2:].split(".")))
    width = max(len(actual), len(required))
    actual += (0,) * (width - len(actual))
    required += (0,) * (width - len(required))
    if constraint.startswith(">="):
        return actual >= required
    public = installed.split("+", 1)[0].lstrip("vV")
    return actual == required and re.fullmatch(r"\d+(?:\.\d+)*", public) is not None


def probe_runtime():
    requirements = runtime_requirements()
    packages = {name: version(name) for name in requirements}
    missing = [name for name, value in packages.items() if value is None]
    outdated = [dict(name=name, requiredVersion=requirements[name], installedVersion=value)
                for name, value in packages.items()
                if value is not None and not version_matches(value, requirements[name])]
    configure_cuda()
    available = False
    try:
        import ctranslate2
        available = ctranslate2.get_cuda_device_count() > 0
    except (ImportError, RuntimeError, OSError):
        pass
    name, total, _ = gpu_info()
    return dict(pythonVersion=sys.version.split()[0], ctranslate2=version("ctranslate2"),
                fasterWhisper=version("faster-whisper"), cudaAvailable=available,
                gpuName=name, gpuMemoryMiB=total,
                packages={key: value for key, value in packages.items() if value is not None},
                missingPackages=missing, packageRequirements=requirements,
                outdatedPackages=outdated)
