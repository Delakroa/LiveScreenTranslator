"""CPU translation worker. Each UTF-8 line is an independent JSON list of strings."""

import json
import os
from pathlib import Path
import sys

import ctranslate2
import sentencepiece


def main():
    # Accept both forms of the .NET input stream (with or without an initial BOM).
    sys.stdin.reconfigure(encoding="utf-8-sig")
    sys.stdout.reconfigure(encoding="utf-8")

    # Use short relative paths even if the unpacked application path contains Cyrillic.
    os.chdir(Path(__file__).resolve().parent)
    source = sentencepiece.SentencePieceProcessor(model_file="model/source.spm")
    target = sentencepiece.SentencePieceProcessor(model_file="model/target.spm")
    model = ctranslate2.Translator(
        "model", device="cpu", compute_type="int8", inter_threads=1,
        intra_threads=1 if "--quiet" in sys.argv else 4,
    )
    print("READY", flush=True)

    for line in sys.stdin:
        try:
            texts = json.loads(line)
            if not isinstance(texts, list) or not all(isinstance(s, str) for s in texts):
                raise ValueError("Expected an array of strings")
        except (ValueError, TypeError, RecursionError):
            print("[]", flush=True)
            continue

        try:
            # Empty results tell the overlay to keep the corresponding original visible.
            translations = [""] * len(texts)
            indices, batch = [], []
            for index, text in enumerate(texts):
                if not text.strip():
                    continue
                pieces = source.encode(text, out_type=str)
                if len(pieces) > 512:
                    continue
                indices.append(index)
                batch.append(pieces + ["</s>"])

            if batch:
                results = model.translate_batch(
                    batch, beam_size=4, max_batch_size=8, max_input_length=513,
                    max_decoding_length=128, disable_unk=True
                )
                for index, result in zip(indices, results, strict=True):
                    tokens = result.hypotheses[0]
                    if len(tokens) < 128:
                        translations[index] = target.decode(tokens)
        except Exception:
            # EOF tells the parent to restart the worker. Never print the input or engine error.
            return 1
        print(json.dumps(translations, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    sys.exit(main())
