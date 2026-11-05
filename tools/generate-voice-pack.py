"""Generate local WAVs from the Japanese scripts; standard library only, no cloud account."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import urllib.error
import urllib.parse
import urllib.request
import wave


def request(base, endpoint, payload, method="POST"):
    data = json.dumps(payload, ensure_ascii=False).encode("utf-8") if method == "POST" else None
    url = base.rstrip("/") + endpoint
    if method == "GET":
        url += "?" + urllib.parse.urlencode(payload)
    req = urllib.request.Request(url, data=data, method=method,
                                 headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=180) as response:
            return response.read()
    except urllib.error.HTTPError as error:
        raise RuntimeError(f"TTS returned HTTP {error.code}: {error.read(2000).decode('utf-8', errors='replace')}") from error


def validate_audio(data):
    with wave.open(io.BytesIO(data), "rb") as audio:
        duration = audio.getnframes() / audio.getframerate()
        if audio.getnchannels() not in (1, 2) or not 0.15 <= duration <= 90:
            raise ValueError("Generated audio has an invalid duration or channel count")
        return duration


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", type=Path, required=True)
    parser.add_argument("--reference", type=Path, required=True)
    parser.add_argument("--reference-text", type=Path, required=True, help="UTF-8 file with exact Japanese reference transcript")
    parser.add_argument("--service", default="http://127.0.0.1:9880")
    parser.add_argument("--gpt", type=Path)
    parser.add_argument("--sovits", type=Path)
    parser.add_argument("--id", action="append", help="Generate selected line IDs only; may repeat")
    parser.add_argument("--overwrite", action="store_true")
    parser.add_argument("--dry-run", action="store_true", help="Validate input and list scripts without calling the server")
    args = parser.parse_args()
    service = urllib.parse.urlsplit(args.service)
    if service.scheme != "http" or service.hostname not in ("127.0.0.1", "localhost") or service.username is not None or service.password is not None or service.path not in ("", "/") or service.query or service.fragment:
        parser.error("This tool accepts a local service only")
    manifest = json.loads(args.manifest.read_text(encoding="utf-8-sig"))
    reference = args.reference.resolve(strict=True)
    reference_text = args.reference_text.read_text(encoding="utf-8-sig").strip()
    if not reference_text:
        parser.error("Reference transcript must not be empty")
    lines = manifest["lines"]
    known_ids = [line["id"] for line in lines]
    if len(known_ids) != len(set(known_ids)) or (args.id and set(args.id) - set(known_ids)):
        parser.error("Duplicate or unknown line ID")
    root = args.manifest.resolve().parent
    for key, endpoint in (("gpt", "/set_gpt_weights"), ("sovits", "/set_sovits_weights")):
        model = getattr(args, key)
        if model:
            model = model.resolve(strict=True)
            if not args.dry_run:
                request(args.service, endpoint, {"weights_path": str(model)}, method="GET")
    for line in lines:
        if args.id and line["id"] not in args.id:
            continue
        output = (root / line["audio"]).resolve()
        if root not in output.parents or output.suffix.lower() != ".wav" or not line["speechText"].strip():
            raise ValueError("Unsafe output path or missing Japanese script")
        if args.dry_run:
            print(f"{line['id']}: {line['speechText']} -> {output}")
            continue
        if output.exists() and not args.overwrite:
            print(f"Skipped existing audio: {line['id']}")
            continue
        payload = {"text": line["speechText"], "text_lang": "all_ja", "ref_audio_path": str(reference),
                   "prompt_text": reference_text, "prompt_lang": "all_ja", "media_type": "wav",
                   "streaming_mode": False, "speed_factor": 1.0, "seed": 42,
                   "text_split_method": "cut0", "batch_size": 1, "parallel_infer": False}
        data = request(args.service, "/tts", payload)
        duration = validate_audio(data)
        output.parent.mkdir(parents=True, exist_ok=True)
        temporary = output.with_suffix(".wav.partial")
        temporary.write_bytes(data)
        os.replace(temporary, output)
        metadata = {"id": line["id"], "synthetic": True, "durationSeconds": duration,
                    "speechTextSha256": hashlib.sha256(line["speechText"].encode("utf-8")).hexdigest(),
                    "audioSha256": hashlib.sha256(data).hexdigest()}
        output.with_suffix(".generated.json").write_text(json.dumps(metadata, ensure_ascii=False, indent=2), encoding="utf-8")
        print(f"Generated {line['id']}: {duration:.2f}s")


if __name__ == "__main__":
    main()
