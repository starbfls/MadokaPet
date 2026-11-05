"""Make restrained alternatives using the reference preferred in the user's third sample."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import urllib.request

root = Path(r"D:\AI\MadokaVoice")
project = Path(__file__).resolve().parent.parent
repository = root / "GPT-SoVITS"
for key, relative in {"HF_HOME":"cache/huggingface", "TORCH_HOME":"cache/torch", "MODELSCOPE_CACHE":"cache/modelscope", "TEMP":"temp", "TMP":"temp", "NLTK_DATA":"cache/nltk"}.items():
    os.environ[key] = str(root / relative)
os.environ.update({"HF_HUB_OFFLINE":"1", "TRANSFORMERS_OFFLINE":"1", "PYTHONUTF8":"1", "PYTHONNOUSERSITE":"1"})
os.environ["PATH"] = str(repository) + os.pathsep + os.environ.get("PATH", "")
spec = importlib.util.spec_from_file_location("generator", project / "tools/generate-voice-pack.py")
generator = importlib.util.module_from_spec(spec)
spec.loader.exec_module(generator)
import numpy as np
import soundfile as sf

output = root / "output/ourstream-madoka/refinement-02"
output.mkdir(parents=True, exist_ok=True)
reference = root / "references/ourstream-support.wav"
reference_text = reference.with_suffix(".txt").read_text(encoding="utf-8").strip()
variants = [
    {"id":"startup_a", "caption":"……我在。你继续。", "segments":["……います。", "続けてください。"], "speed":.70, "gap":.75, "seed":42},
    {"id":"startup_b", "caption":"……我在。你继续工作。", "segments":["……います。", "作業、続けてください。"], "speed":.72, "gap":.90, "seed":7},
    {"id":"quota_a", "caption":"数字不会因为多看几次就变多。", "segments":["何度見ても、数字は増えません。"], "speed":.80, "gap":0, "seed":42},
    {"id":"quota_b", "caption":"看多少遍，数字也不会增加。", "segments":["何度見たって、数字は増えません。"], "speed":.80, "gap":0, "seed":7}
]
worker = None


def available():
    try:
        with urllib.request.urlopen("http://127.0.0.1:9880/openapi.json", timeout=2) as response:
            return "/tts" in json.load(response).get("paths", {})
    except OSError:
        return False


try:
    log = (output / "generation-service.log").open("w", encoding="utf-8")
    if not available():
        worker = subprocess.Popen([sys.executable, "-u", "api_v2.py", "-a", "127.0.0.1", "-p", "9880", "-c", str(root / "tts-madoka.yaml")],
            cwd=repository, stdout=log, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
        deadline = time.monotonic() + 180
        while time.monotonic() < deadline and worker.poll() is None and not available():
            time.sleep(1)
    if not available():
        raise RuntimeError("Local model did not start")
    for variant in variants:
        clips = []
        for i, text in enumerate(variant["segments"]):
            part = output / (variant["id"] + f"-part-{i}.wav")
            if not part.exists():
                payload = {"text":text, "text_lang":"all_ja", "ref_audio_path":str(reference), "prompt_text":reference_text,
                    "prompt_lang":"all_ja", "media_type":"wav", "streaming_mode":False, "speed_factor":variant["speed"],
                    "seed":variant["seed"], "text_split_method":"cut0", "batch_size":1, "parallel_infer":False, "fragment_interval":0}
                audio = generator.request("http://127.0.0.1:9880", "/tts", payload)
                generator.validate_audio(audio)
                part.write_bytes(audio)
            samples, rate = sf.read(part)
            if samples.ndim != 1 or rate != 32000:
                raise RuntimeError("Unexpected V2Pro sample format")
            # Trim only very quiet padding. Preserve the full phoneme tails and breaths.
            active = np.flatnonzero(np.abs(samples) > max(.00015, np.max(np.abs(samples))*.002))
            if not len(active):
                raise RuntimeError("Silent generated speech")
            begin = max(0, active[0] - int(.075*rate))
            end = min(len(samples), active[-1] + int(.10*rate))
            clips.append(samples[begin:end])
        combined = []
        for i, clip in enumerate(clips):
            if i:
                combined.append(np.zeros(int(variant["gap"]*32000)))
            combined.append(clip)
        raw = output / (variant["id"] + ".wav")
        sf.write(raw, np.concatenate(combined), 32000, subtype="PCM_16")
        listening = output / (variant["id"] + "-listen.wav")
        subprocess.run([str(repository / "ffmpeg.exe"), "-hide_banner", "-loglevel", "error", "-y", "-i", str(raw),
            "-af", "loudnorm=I=-20:TP=-2:LRA=7", "-ar", "44100", "-ac", "1", "-c:a", "pcm_s16le", str(listening)], check=True)
        subprocess.run([str(repository / "ffmpeg.exe"), "-hide_banner", "-loglevel", "error", "-y", "-i", str(listening),
            "-c:a", "libmp3lame", "-b:a", "128k", str(output / (variant["id"] + ".mp3"))], check=True)
        variant["durationSeconds"] = len(np.concatenate(combined))/32000
        variant["reference"] = str(reference)
        print(json.dumps(variant, ensure_ascii=False), flush=True)
    (output / "preview-info.json").write_text(json.dumps({"synthetic":True,"fineTuned":False,"humanListeningVerified":False,
        "acceptedPriorSample":"night_001","variants":variants}, ensure_ascii=False, indent=2), encoding="utf-8")
finally:
    if worker is not None and worker.poll() is None:
        worker.terminate()
        try:
            worker.wait(timeout=10)
        except subprocess.TimeoutExpired:
            worker.kill(); worker.wait()
    if "log" in locals():
        log.close()
