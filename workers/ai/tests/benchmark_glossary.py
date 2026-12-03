"""Opt-in real-model acceptance: NM_AI_TESTS=1. No downloads or external calls."""
import argparse
from collections import Counter
import json
import os
from pathlib import Path
import threading
import time

from neve_ai.glossary import count_term, matches, translate, validate_entries
from neve_ai.mt import CachedTranslator, NllbTranslator, QwenTranslator
from neve_ai.runtime import configure_cuda


PAIRS = [
    ("NeveMedia", "NeveMedia", "星河", "Ngân Hà"),
    ("Aurora", "Cực Quang", "极光", "Cực Quang"),
    ("neural network", "mạng nơ ron", "神经网络", "mạng nơ ron"),
    ("machine learning", "học máy", "机器学习", "học máy"),
    ("data pipeline", "luồng dữ liệu", "数据管道", "luồng dữ liệu"),
]
EN = [
    "Please open NeveMedia and check the settings.",
    "Aurora is the name of our new project.",
    "This neural network can recognize images.",
    "We use machine learning to improve the results.",
    "The data pipeline processes files every morning.",
    "NeveMedia works without an internet connection.",
    "Please send this document to Aurora.",
    "The neural network needs more training data.",
    "Our team is studying machine learning today.",
    "Please restart the data pipeline after the update.",
    "You can change the language in NeveMedia.",
    "Aurora will be ready tomorrow morning.",
    "A neural network is part of this system.",
    "Machine learning helps us find useful information.",
    "The data pipeline is running normally now.",
    "Aurora uses a neural network to process images.",
    "NeveMedia supports the new data pipeline.",
    "We added machine learning to Aurora.",
    "The neural network and the data pipeline are ready.",
    "Open NeveMedia before starting machine learning.",
]
ZH = [
    "请打开星河并检查设置。", "极光是我们新项目的名字。", "这个神经网络可以识别图像。",
    "我们使用机器学习来改善结果。", "数据管道每天早上处理文件。", "星河不需要网络连接也能工作。",
    "请把这份文件发给极光。", "神经网络需要更多训练数据。", "我们团队今天正在研究机器学习。",
    "更新后请重新启动数据管道。", "你可以在星河中更改语言。", "极光明天早上就会准备好。",
    "神经网络是这个系统的一部分。", "机器学习帮助我们找到有用的信息。", "数据管道现在运行正常。",
    "极光使用神经网络处理图像。", "星河支持新的数据管道。", "我们给极光添加了机器学习功能。",
    "神经网络和数据管道都准备好了。", "开始机器学习之前先打开星河。",
]


def main():
    if os.environ.get("NM_AI_TESTS") != "1":
        raise SystemExit("Set NM_AI_TESTS=1 to run installed models.")
    parser = argparse.ArgumentParser()
    parser.add_argument("--nllb", required=True)
    parser.add_argument("--qwen", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--prompt-variant", choices=("baseline", "exact"), default="baseline")
    args = parser.parse_args()
    configure_cuda()
    previous = json.loads(Path(args.out).read_text(encoding="utf-8")) if Path(args.out).is_file() else {}
    baseline = previous.get("baselineRows", previous.get("rows", []))
    comparison_runs = previous.get("comparisonRuns", [])
    if previous.get("variants"):
        comparison_runs.append(dict(variants=previous["variants"],
            qualityReview="Exact-prompt variant retained targets after case normalization, but reversed before/after in the final zh sentence. Rejected in favor of the original prompt plus case normalization."))
    if args.prompt_variant == "exact":
        import neve_ai.glossary as glossary_module
        original_prompt_entries = glossary_module.prompt_entries
        glossary_module.prompt_entries = lambda found: original_prompt_entries(found).replace(
            "(data):", "(data). Copy targets verbatim, including capitalization, accents and punctuation, even at sentence start:")
    rows, details, variants = [], [], []
    for engine_id, factory, model in [("nllb", NllbTranslator, args.nllb), ("qwen", QwenTranslator, args.qwen)]:
        loading = time.monotonic()
        print("Loading " + engine_id, flush=True)
        engine = CachedTranslator(factory(dict(path=model, device="cuda", computeType="int8_float16")))
        load_seconds = round(time.monotonic() - loading, 2)
        print(f"Loaded {engine_id} in {load_seconds}s", flush=True)
        raw_outputs = []
        if engine_id == "qwen":
            original_translate = engine.engine.translate
            def capture_raw(*args, **kwargs):
                value = original_translate(*args, **kwargs)
                raw_outputs.append(value)
                return value
            engine.engine.translate = capture_raw
        try:
            for language, sentences, offset in [("en", EN, 0), ("zh", ZH, 2)]:
                entries = validate_entries([dict(source=p[offset], target=p[offset + 1], sourceLang=language, targetLang="vi") for p in PAIRS])
                total, kept, raw_kept, failures, artifacts, raw_artifacts = 0, 0, 0, 0, 0, 0
                stats = {}
                started = time.monotonic()
                for text in sentences:
                    found = matches(text, entries, language, "vi")
                    required = Counter(m[3]["target"] for m in found)
                    total += len(found)
                    raw_outputs.clear()
                    try:
                        output = translate(engine, text, language, "vi", [], threading.Event(), entries, stats)
                        kept += sum(min(count_term(output, term), count) for term, count in required.items())
                        artifacts += int("ZXQGLOSS" in output or "QXZ" in output)
                        example = dict(engine=engine_id, language=language, source=text, output=output)
                        if raw_outputs:
                            example["rawOutput"] = raw_outputs[-1]
                            raw_kept += sum(min(count_term(raw_outputs[-1], term), count) for term, count in required.items())
                            raw_artifacts += int("ZXQGLOSS" in raw_outputs[-1] or "QXZ" in raw_outputs[-1])
                        details.append(example)
                    except Exception as exc:
                        failures += 1
                        details.append(dict(engine=engine_id, language=language, source=text, error=getattr(exc, "code", type(exc).__name__)))
                    print(f"{engine_id} {language}: {len([e for e in details if e['engine'] == engine_id and e['language'] == language])}/{len(sentences)}", flush=True)
                row = dict(engine=engine_id, language=language, sentences=len(sentences), occurrences=total,
                           retained=kept, percent=round(100 * kept / total, 2), failures=failures,
                           placeholderArtifacts=artifacts, fallbacks=stats.get("fallbacks", 0), seconds=round(time.monotonic() - started, 2),
                           loadSeconds=load_seconds, llmCalls=len(sentences) if engine_id == "qwen" else 0)
                rows.append(row)
                if engine_id == "qwen":
                    variants.append(dict(row, variant=args.prompt_variant + "-prompt-raw", retained=raw_kept, percent=round(100 * raw_kept / total, 2), placeholderArtifacts=raw_artifacts))
                    variants.append(dict(row, variant=args.prompt_variant + "-prompt-canonical-target-case"))
                print(json.dumps(row), flush=True)
        finally:
            engine.close()
    Path(args.out).write_text(json.dumps(dict(rows=rows, baselineRows=baseline, variants=variants, comparisonRuns=comparison_runs,
        measurement="Same 20 sentences/25 occurrences and five entries per language. Raw and canonical outputs share identical inference calls; seconds include inference plus deterministic string processing, exclude model loading. Exact case-sensitive target occurrence count. No retries or inserted terms.",
        syntheticExamples=details), ensure_ascii=False, indent=2), encoding="utf-8")
    if any(r["percent"] < 90 or r["placeholderArtifacts"] or r["failures"] for r in rows):
        raise SystemExit(1)
    en = next(r for r in rows if r["engine"] == "qwen" and r["language"] == "en")
    if en["seconds"] > 1.6 * 22.53:
        raise SystemExit("Qwen en latency exceeds 1.6x baseline.")


if __name__ == "__main__":
    main()
