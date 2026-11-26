import json, os, time
import ctranslate2, psutil
from transformers import AutoTokenizer

here = os.path.dirname(os.path.abspath(__file__))
mdir = os.path.join(here, "models", "nllb600m-ct2-int8")
tok_cache = AutoTokenizer.from_pretrained(mdir)  # tokenizer.json shipped with the CT2 repo

pairs = [
    ("eng_Latn", "This new model significantly improves performance while keeping a smaller size."),
    ("eng_Latn", "We first check the settings, then record the screen and copy the video to send it quickly."),
    ("eng_Latn", "The subtitles are generated locally without any cloud service."),
    ("zho_Hans", "我们先检查一下设置，然后录制屏幕，再把视频复制出来快速发送。"),
    ("zho_Hans", "字幕全部在本地生成，不需要任何云服务。"),
    ("zho_Hans", "请注意，转写要把名字和数字，比如二零二六年，保持正确。"),
]
proc = psutil.Process()
rows = []
for dev in ["cpu"]:
    t0 = time.time()
    tr = ctranslate2.Translator(mdir, device=dev, compute_type="int8", inter_threads=1, intra_threads=4)
    load = time.time() - t0
    lat = []
    for src, text in pairs * 3:
        tok_cache.src_lang = src
        toks = tok_cache.convert_ids_to_tokens(tok_cache.encode(text))
        t0 = time.time()
        out = tr.translate_batch([toks], target_prefix=[["vie_Latn"]], beam_size=1, max_decoding_length=128)
        lat.append(time.time() - t0)
        hyp = out[0].hypotheses[0][1:]
        res = tok_cache.decode(tok_cache.convert_tokens_to_ids(hyp))
        if len(lat) <= len(pairs):
            rows.append({"src": text, "vi": res})
    lat.sort()
    print(json.dumps({"device": dev, "load_s": round(load, 2), "latency_p50_s": round(lat[len(lat) // 2], 3),
                      "latency_max_s": round(lat[-1], 3), "rss_mib": round(proc.memory_info().rss / 2**20)}))
for r in rows:
    print(r["src"], "->", r["vi"])
