"""Inspect supplied recordings and make Japanese ASR candidates; preserves the input file."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess

parser = argparse.ArgumentParser()
parser.add_argument("--root", type=Path, default=Path(r"D:\AI\MadokaVoice"))
parser.add_argument("--input", type=Path, required=True)
parser.add_argument("--model", default="small")
parser.add_argument("--name", default="ourstream-madoka")
args = parser.parse_args()
root = args.root.resolve()
if root.drive.upper() != "D:":
    parser.error("All processing must stay on D:")
for key, relative in {"HF_HOME": "cache/huggingface", "TORCH_HOME": "cache/torch", "TEMP": "temp", "TMP": "temp"}.items():
    os.environ[key] = str(root / relative)
os.environ["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1"
os.environ["PYTHONUTF8"] = "1"
source = args.input.resolve(strict=True)
output = root / "output" / args.name
output.mkdir(parents=True, exist_ok=True)
ffmpeg = root / "GPT-SoVITS" / "ffmpeg.exe"
ffprobe = root / "GPT-SoVITS" / "ffprobe.exe"
metadata = json.loads(subprocess.check_output([str(ffprobe), "-v", "error", "-show_format", "-show_streams", "-of", "json", str(source)]))
metadata["sha256"] = hashlib.sha256(source.read_bytes()).hexdigest()
metadata["sourceNote"] = "User supplied YouTube audio: 【シャニソン】OurSTREAM「樋口 円香」【アイドルマスター】"
(output / "source-info.json").write_text(json.dumps(metadata, ensure_ascii=False, indent=2), encoding="utf-8")
decoded = output / "source-16k.wav"
if not decoded.exists():
    subprocess.run([str(ffmpeg), "-hide_banner", "-loglevel", "error", "-i", str(source), "-vn", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", str(decoded)], check=True)
import torch

handles = []
if os.name == "nt":
    library = Path(torch.__file__).parent / "lib"
    handles.append(os.add_dll_directory(str(library)))
    os.environ["PATH"] = str(library) + os.pathsep + os.environ.get("PATH", "")
from faster_whisper import WhisperModel

print("Loading Japanese ASR: " + args.model, flush=True)
model = WhisperModel(args.model, device="cuda", compute_type="float16", download_root=str(root / "asr-models"), cpu_threads=4)
segments, info = model.transcribe(str(decoded), language="ja", beam_size=5, condition_on_previous_text=False,
    word_timestamps=True, vad_filter=True, vad_parameters={"min_silence_duration_ms": 350, "speech_pad_ms": 180})
records = []
with (output / ("transcript-" + args.model + ".jsonl")).open("w", encoding="utf-8") as log:
    for segment in segments:
        row = {"start": segment.start, "end": segment.end, "text": segment.text, "avgLogprob": segment.avg_logprob,
               "noSpeechProb": segment.no_speech_prob, "compressionRatio": segment.compression_ratio,
               "words": [{"start": w.start, "end": w.end, "text": w.word, "probability": w.probability} for w in segment.words or []]}
        records.append(row)
        log.write(json.dumps(row, ensure_ascii=False) + "\n"); log.flush()
        print(f"{segment.start:7.2f}-{segment.end:7.2f} {segment.avg_logprob:.2f} {segment.text}", flush=True)
(output / ("transcript-" + args.model + ".json")).write_text(json.dumps({"automaticTranscript": True, "model": args.model, "language": info.language, "segments": records}, ensure_ascii=False, indent=2), encoding="utf-8")
candidates = [r for r in records if 3 <= r["end"] - r["start"] <= 9.3 and r["avgLogprob"] > -.65 and r["noSpeechProb"] < .5 and len(r["text"].strip()) >= 10]
candidates.sort(key=lambda r: -r["avgLogprob"])
for index, row in enumerate(candidates[:8], 1):
    start = max(0, row["start"] - .10)
    end = min(float(metadata["format"]["duration"]), row["end"] + .15)
    target = output / f"candidate-{index:02d}.wav"
    subprocess.run([str(ffmpeg), "-hide_banner", "-loglevel", "error", "-y", "-ss", str(start), "-i", str(source), "-t", str(end - start),
                    "-vn", "-ac", "1", "-ar", "44100", "-c:a", "pcm_s16le", str(target)], check=True)
    (output / f"candidate-{index:02d}.txt").write_text(row["text"].strip(), encoding="utf-8")
    row["candidate"] = target.name
(output / "candidates.json").write_text(json.dumps(candidates[:8], ensure_ascii=False, indent=2), encoding="utf-8")
print(f"Prepared {len(candidates[:8])} ASR candidates; transcript and audio require review before voice generation.", flush=True)
