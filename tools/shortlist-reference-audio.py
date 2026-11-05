"""Cross-check short Japanese reference candidates with a second local ASR model."""
import json
import os
from pathlib import Path
import subprocess

root = Path(r"D:\AI\MadokaVoice")
for key, relative in {"HF_HOME": "cache/huggingface", "TORCH_HOME": "cache/torch", "TEMP": "temp", "TMP": "temp"}.items():
    os.environ[key] = str(root / relative)
os.environ["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1"
import torch
handles = [os.add_dll_directory(str(Path(torch.__file__).parent / "lib"))]
os.environ["PATH"] = str(Path(torch.__file__).parent / "lib") + os.pathsep + os.environ.get("PATH", "")
import numpy as np
import soundfile as sf
from faster_whisper import WhisperModel

source = root / "input/videoplayback.m4a"
output = root / "output/ourstream-madoka/shortlist"
output.mkdir(parents=True, exist_ok=True)
choices = [
    {"id": "calm", "start": 13.62, "end": 17.22, "draftText": "今日はお集まりいただいてありがとうございます。"},
    {"id": "dry", "start": 296.55, "end": 302.70, "draftText": "皆さんわかっているようなので、発表しません。"},
    {"id": "support", "start": 169.15, "end": 173.72, "draftText": "何が辛いのかはわからないし、無責任なことは言えないけど。"}
]
ffmpeg = root / "GPT-SoVITS/ffmpeg.exe"
for row in choices:
    target = output / (row["id"] + ".wav")
    subprocess.run([str(ffmpeg), "-hide_banner", "-loglevel", "error", "-y", "-ss", str(row["start"]), "-i", str(source),
                    "-t", str(row["end"] - row["start"]), "-vn", "-ac", "1", "-ar", "44100", "-c:a", "pcm_s16le", str(target)], check=True)
    row["file"] = str(target)
    samples, rate = sf.read(target)
    row["duration"] = len(samples) / rate
    row["peakDbFS"] = float(20 * np.log10(max(1e-10, np.max(np.abs(samples)))))
    row["rmsDbFS"] = float(20 * np.log10(max(1e-10, np.sqrt(np.mean(samples**2)))))
    row["clippedSamples"] = int(np.sum(np.abs(samples) >= .999))
print("Loading independent base ASR for short candidates", flush=True)
model = WhisperModel("base", device="cuda", compute_type="float16", download_root=str(root / "asr-models"), cpu_threads=4)
for row in choices:
    segments, _ = model.transcribe(row["file"], language="ja", beam_size=5, condition_on_previous_text=False, vad_filter=False)
    row["baseAsrText"] = "".join(segment.text for segment in segments).strip()
    print(json.dumps(row, ensure_ascii=False), flush=True)
samples, rate = sf.read(root / "output/ourstream-madoka/source-16k.wav")
frames = samples[:len(samples)//320*320].reshape(-1,320)
energy = 20*np.log10(np.maximum(1e-10,np.sqrt(np.mean(frames**2,axis=1))))
background = []
for start, end in [(17.3,18.2),(179,185),(210,214),(333,340)]:
    block = samples[int(start*rate):int(end*rate)]
    level = float(20*np.log10(max(1e-10,np.sqrt(np.mean(block**2)))))
    background.append({"start":start,"end":end,"rmsDbFS":level})
report = {"automaticTranscript":True,"humanListeningVerified":False,"candidates":choices,
          "rmsFramePercentilesDbFS":dict(zip(["p05","p25","p50","p90"],map(float,np.percentile(energy,[5,25,50,90])))),
          "nonSpeechWindowMeasurements":background}
(output / "reference-review.json").write_text(json.dumps(report, ensure_ascii=False, indent=2),encoding="utf-8")
