import json, subprocess, sys, time, wave, os, glob
import psutil
from faster_whisper import WhisperModel

here = os.path.dirname(os.path.abspath(__file__))
# CUDA DLLs from pip wheels
for p in glob.glob(os.path.join(here, "venv", "Lib", "site-packages", "nvidia", "*", "bin")):
    os.add_dll_directory(p)
    os.environ["PATH"] = p + os.pathsep + os.environ["PATH"]


def vram_mib():
    out = subprocess.run(["nvidia-smi", "--query-gpu=memory.used", "--format=csv,noheader,nounits"],
                         capture_output=True, text=True).stdout.strip()
    return int(out.splitlines()[0])


def dur(path):
    with wave.open(path) as w:
        return w.getnframes() / w.getframerate()


def repeat(path, n, out):
    with wave.open(path) as w:
        params, frames = w.getparams(), w.readframes(w.getnframes())
    with wave.open(out, "wb") as o:
        o.setparams(params)
        for _ in range(n):
            o.writeframes(frames)
    return out


samples = {
    "en": (repeat(os.path.join(here, "out", "en.wav"), 6, os.path.join(here, "out", "en6.wav")), "en"),
    "zh": (repeat(os.path.join(here, "out", "zh.wav"), 6, os.path.join(here, "out", "zh6.wav")), "zh"),
}
configs = [
    ("small", "cuda", "int8_float16"),
    ("large-v3-turbo", "cuda", "int8_float16"),
    ("large-v3-turbo", "cuda", "float16"),
    ("small", "cpu", "int8"),
]
results = []
proc = psutil.Process()
for name, dev, ct in configs:
    base_v = vram_mib()
    t0 = time.time()
    try:
        m = WhisperModel(name, device=dev, compute_type=ct, download_root=os.path.join(here, "models"))
    except Exception as e:
        results.append({"model": name, "device": dev, "compute": ct, "error": str(e)[:200]})
        continue
    load_s = time.time() - t0
    row = {"model": name, "device": dev, "compute": ct, "load_s": round(load_s, 2),
           "vram_after_load_mib": vram_mib() - base_v}
    for key, (path, lang) in samples.items():
        d = dur(path)
        t0 = time.time()
        segs, info = m.transcribe(path, language=lang, beam_size=1, vad_filter=True)
        text = "".join(s.text for s in segs)
        el = time.time() - t0
        row[key] = {"audio_s": round(d, 1), "rtf": round(el / d, 3), "text_head": text[:140]}
    row["vram_peak_mib"] = vram_mib() - base_v
    row["rss_mib"] = round(proc.memory_info().rss / 2**20)
    results.append(row)
    del m
json.dump(results, open(os.path.join(here, "out", "asr_results.json"), "w", encoding="utf-8"),
          ensure_ascii=False, indent=1)
print(json.dumps(results, ensure_ascii=False, indent=1))
