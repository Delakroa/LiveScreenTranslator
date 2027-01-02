"""LST-30. Автономное сравнение на вымышленных репликах. Запуск из корня репозитория."""

import argparse
from contextlib import contextmanager
import json
from math import ceil
import os
from pathlib import Path
import random
import runpy
import secrets
import socket
from statistics import median
import subprocess
import sys
import time
import urllib.error
import urllib.request


INTERVAL = 0.25


def opus_worker():
    """Параметры worker/translate.py --quiet. Префикс включается только в опыте с историей."""
    import ctranslate2
    import sentencepiece

    sys.stdin.reconfigure(encoding="utf-8")
    src = sentencepiece.SentencePieceProcessor(model_file="model/source.spm")
    tgt = sentencepiece.SentencePieceProcessor(model_file="model/target.spm")
    engine = ctranslate2.Translator("model", device="cpu", compute_type="int8",
                                  inter_threads=1, intra_threads=1)
    print("READY", flush=True)
    for line in sys.stdin:
        text, prior = json.loads(line)
        prefix = tgt.encode(prior, out_type=str) if prior else []
        tokens = engine.translate_batch(
            [src.encode(text, out_type=str) + ["</s>"]],
            target_prefix=[prefix] if prefix else None, min_decoding_length=len(prefix) + 1,
            beam_size=4, max_batch_size=8, max_input_length=513,
            max_decoding_length=128, disable_unk=True,
        )[0].hypotheses[0]
        if tokens[:len(prefix)] != prefix:
            raise RuntimeError("Нарушен заданный префикс")
        result = tgt.decode(tokens[len(prefix):]) if len(tokens) < 128 else ""
        print(json.dumps(result), flush=True)


def messages(tag, case, mode):
    src = case["source"]
    before, prior = case["before"], case["prior_ru"]
    gender = case["gender"] if mode == "gender" else ""
    if tag.startswith("hy"):
        if mode == "plain":
            user = f"Translate the following text into Russian. Output only the translation:\n\n{src}"
        else:
            hint = f"Current speaker gender: {gender}.\n" if gender else ""
            user = (f"[Background Information]\nPrevious line: {before}\n"
                    f"Previous translation: {prior}\n{hint}"
                    "Translate the following text into Russian using this background. "
                    f"Return only the translation.\n[Source Text]\n{src}")
        return [{"role": "user", "content": user}]

    rules = f"RULES: speaker gender: {gender}.\n" if gender else ""
    system = (f"TASK: Translate English subtitles into Russian.\n{rules}STYLE: neutral.\n"
              "Translate only CURRENT_SOURCE. Use PREVIOUS_SOURCE and PREVIOUS_TRANSLATION "
              "as background. Keep the meaning and tone. Output just the translation.")
    user = f"[CURRENT_SOURCE]\n{src}"
    if mode != "plain":
        user = f"[PREVIOUS_SOURCE]\n{before}\n\n[PREVIOUS_TRANSLATION]\n{prior}\n\n" + user
    return [{"role": "system", "content": system}, {"role": "user", "content": user}]


@contextmanager
def worker(args, tag, log):
    flags = dict(creationflags=subprocess.CREATE_NO_WINDOW, stderr=log)
    if tag == "opus":
        env = dict(os.environ, OPENBLAS_NUM_THREADS="1", OMP_NUM_THREADS="1")
        proc = subprocess.Popen(
            [sys.executable, "-I", "-B", "-u", str(Path(__file__).resolve()), "--opus-worker"],
            cwd=args.engine, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            encoding="utf-8", **flags,
        )

        def translate(case, mode):
            src, prior = case["source"], ""
            if mode != "plain":
                src, prior = case["before"] + " " + src, case["prior_ru"]
            proc.stdin.write(json.dumps([src, prior]) + "\n")
            proc.stdin.flush()
            return json.loads(proc.stdout.readline())
    else:
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]
        host = f"http://127.0.0.1:{port}"
        token = secrets.token_urlsafe(24)
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

        def request(path, payload=None):
            data = json.dumps(payload).encode() if payload else None
            req = urllib.request.Request(host + path, data=data, headers={
                "Content-Type": "application/json", "Authorization": "Bearer " + token,
            })
            with opener.open(req, timeout=30 if data else 2) as res:
                return json.load(res)

        def translate(case, mode):
            result = request("/v1/chat/completions", {
                "messages": messages(tag, case, mode), "temperature": 0, "max_tokens": 128,
                "seed": 44, "stream": False, "cache_prompt": False,
            })["choices"][0]
            if result["finish_reason"] == "length":
                return ""
            return result["message"]["content"].strip()

        filename = next(m["name"] for m in args.manifest if m["id"] == tag)
        device = (["--device", "none", "-ngl", "0", "--no-kv-offload", "--no-op-offload"]
                  if args.cpu else ["--device", "Vulkan0", "-ngl", "99"])
        proc = subprocess.Popen([
            str(args.server.resolve()), "-m", filename, "--offline", "--no-webui",
            "--host", "127.0.0.1", "--port", str(port), "--api-key", token,
            *device, "-lv", "4", "-c", "2048",
            "-np", "1", "-t", "2" if args.cpu else "1", "-tb", "2" if args.cpu else "1",
            "--reasoning", "off",
        ], cwd=args.models, stdout=log, **flags)
    try:
        if tag == "opus":
            if proc.stdout.readline().strip() != "READY":
                raise RuntimeError("OPUS не запущен")
        else:
            deadline = time.monotonic() + 90
            while proc.poll() is None and time.monotonic() < deadline:
                try:
                    if request("/health").get("status") == "ok":
                        break
                except (urllib.error.URLError, TimeoutError, ConnectionError):
                    pass
                time.sleep(0.15)
            else:
                raise RuntimeError(f"Нет ответа от {tag}, см. журнал")
        yield proc.pid, translate
    finally:
        if proc.poll() is None:
            proc.terminate()
        proc.wait(timeout=15)


def snapshot():
    samples = []
    for _ in range(10):
        time.sleep(0.15)
        samples.append(gpu())
    return {k: round(median(s[k] for s in samples), 2) for k in samples[0]}


def trial(pid, translate, mode, cases, repeats, paced=False):
    rng = random.Random(30)
    rows = {c["id"]: dict(id=c["id"], answers=[], ms=[]) for c in cases}
    load = Load(pid).start()
    try:
        for iteration in range(repeats):
            order = rng.sample(cases, len(cases)) if not paced else cases
            for case in order:
                row = rows[case["id"]]
                start = time.perf_counter()
                answer = translate(case, mode)
                elapsed = time.perf_counter() - start
                row["answers"].append(answer)
                row["ms"].append(round(elapsed * 1000, 2))
                time.sleep(max(0, (1 if paced else INTERVAL) - elapsed))
    finally:
        metrics = load.stop()
    times = sorted(t for row in rows.values() for t in row["ms"])
    return dict(p50=median(times), p95=times[ceil(0.95 * len(times)) - 1],
                **{k: round(v, 2) for k, v in metrics.items()}, rows=list(rows.values()))


def benchmark(args, tag):
    cases = json.loads(args.cases.read_text(encoding="utf-8"))[:args.limit]
    modes = {"plain": cases, "history": cases}
    known = [c for c in cases if c["gender"]]
    if tag != "opus" and known:
        modes["gender"] = known
    report = {"tag": tag, "cpu": tag == "opus" or args.cpu, "before": snapshot()}
    print(tag, "before", report["before"])
    with (args.out / (tag + ".log")).open("wb") as log:
        start = time.perf_counter()
        with worker(args, tag, log) as (pid, translate):
            report["startup_s"] = round(time.perf_counter() - start, 2)
            warm = dict(source="We should go.", before="The moon is up.",
                        prior_ru="Луна уже взошла.", gender="male")
            for mode in modes:
                translate(warm, mode)
            # В живом диалоге доступен только собственный перевод предыдущей реплики.
            previous = []
            for c in cases:
                previous.append(translate(dict(c, source=c["before"]), "plain"))
                time.sleep(INTERVAL / 2)
            report["previous"] = previous
            modes["auto"] = [dict(c, prior_ru=ru) for c, ru in zip(cases, previous, strict=True)]
            for mode, subset in modes.items():
                res = report[mode] = trial(pid, translate, mode, subset, args.repeat)
                print(tag, mode, res["p50"], res["p95"], res["vram_peak_mib"])
            if args.pace:
                time.sleep(2)
                report["paced"] = trial(pid, translate, "auto", modes["auto"][::2], 1, True)
            time.sleep(2)
            report["idle"] = snapshot()
        report["after"] = snapshot()
    print(tag, "idle", report["idle"], "after", report["after"])
    (args.out / (tag + ".json")).write_text(json.dumps(report, ensure_ascii=False, indent=2),
                                           encoding="utf-8")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--models", type=Path, default=Path("artifacts/model-30"))
    parser.add_argument("--server", type=Path, default=Path("artifacts/model-19/vulkan/llama-server.exe"))
    parser.add_argument("--engine", type=Path, default=Path(sys.executable).parent)
    parser.add_argument("--cases", type=Path, default=Path("docs/research/LST-30_dialogues.json"))
    parser.add_argument("--out", type=Path, default=Path("artifacts/model-30/out"))
    parser.add_argument("--limit", type=int, default=24)
    parser.add_argument("--repeat", type=int, default=2)
    parser.add_argument("--pace", action="store_true")
    parser.add_argument("--cpu", action="store_true", help="Запустить GGUF на двух потоках CPU")
    parser.add_argument("tags", nargs="*", default=["opus", "hy18", "gem2", "hy7", "gem4"])
    args = parser.parse_args()
    args.manifest = json.loads(Path("docs/research/LST-30_models.json").read_text(encoding="utf-8"))
    allowed = {"opus", *(m["id"] for m in args.manifest)}
    if args.repeat < 1 or args.limit < 1 or not set(args.tags) <= allowed:
        parser.error("Нужны положительные параметры и известные имена моделей")
    if args.cpu:
        args.out = args.out / "cpu"
    args.out.mkdir(parents=True, exist_ok=True)
    for tag in args.tags:
        benchmark(args, tag)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    if "--opus-worker" in sys.argv:
        opus_worker()
    else:
        metrics = runpy.run_path(str(Path(__file__).with_name("bench_load.py")))
        Load, gpu = metrics["Load"], metrics["gpu"]
        main()
