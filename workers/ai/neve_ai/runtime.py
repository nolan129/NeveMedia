"""Runtime inspection, without loading weights or starting network services."""

import importlib.metadata
import os
from pathlib import Path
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


# Core distributions from requirements.txt; platform-specific NVIDIA DLL wheels
# are checked through CUDA availability instead (CPU remains supported).
REQUIRED_PACKAGES = ("faster-whisper", "ctranslate2", "av", "huggingface_hub",
                     "transformers", "tokenizers", "numpy", "sentencepiece", "jinja2")


def probe_runtime():
    packages = {name: version(name) for name in REQUIRED_PACKAGES}
    missing = [name for name, value in packages.items() if value is None]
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
                missingPackages=missing)
