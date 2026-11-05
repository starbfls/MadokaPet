"""Generate three private listening samples using the prepared OurSTREAM references."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import urllib.error
import urllib.request

root = Path(r"D:\AI\MadokaVoice")
project = Path(__file__).resolve().parent.parent
repository = root / "GPT-SoVITS"
for key, relative in {"HF_HOME":"cache/huggingface", "TORCH_HOME":"cache/torch", "MODELSCOPE_CACHE":"cache/modelscope", "TEMP":"temp", "TMP":"temp", "NLTK_DATA":"cache/nltk"}.items():
    os.environ[key] = str(root / relative)
os.environ.update({"HF_HUB_OFFLINE":"1", "TRANSFORMERS_OFFLINE":"1", "PYTHONUTF8":"1", "PYTHONNOUSERSITE":"1"})
os.environ["PATH"] = str(repository) + os.pathsep + os.environ.get("PATH", "")
output = root / "output/ourstream-madoka/preview"
output.mkdir(parents=True, exist_ok=True)
manifest = json.loads((project / "voices/madoka/manifest.json").read_text(encoding="utf-8"))
selection = {"startup_001":"calm", "click_002":"dry", "night_001":"support"}
manifest["lines"] = [line for line in manifest["lines"] if line["id"] in selection]
manifest["note"] = "非官方同人合成语音试听；底模＋参考音频，未微调。尚待人工听感确认。"
(output / "manifest.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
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
        raise RuntimeError("Local model did not start; inspect generation-service.log")
    for line in manifest["lines"]:
        reference = root / "references" / ("ourstream-" + selection[line["id"]] + ".wav")
        print("Generating original Japanese line: " + line["id"], flush=True)
        subprocess.run([sys.executable, str(project / "tools/generate-voice-pack.py"), "--manifest", str(output / "manifest.json"),
            "--reference", str(reference), "--reference-text", str(reference.with_suffix(".txt")), "--id", line["id"]], check=True)
        audio = output / line["audio"]
        # Keep the raw model output; export a modest listening level separately.
        normalized = output / (line["id"] + "-listen.wav")
        subprocess.run([str(repository / "ffmpeg.exe"), "-hide_banner", "-loglevel", "error", "-y", "-i", str(audio),
            "-af", "loudnorm=I=-20:TP=-2:LRA=7", "-ar", "44100", "-ac", "1", "-c:a", "pcm_s16le", str(normalized)], check=True)
        mp3 = output / (line["id"] + ".mp3")
        subprocess.run([str(repository / "ffmpeg.exe"), "-hide_banner", "-loglevel", "error", "-y", "-i", str(normalized),
            "-c:a", "libmp3lame", "-b:a", "128k", str(mp3)], check=True)
        line["reference"] = str(reference)
        line["listeningFile"] = str(mp3)
        line["audioSha256"] = hashlib.sha256(audio.read_bytes()).hexdigest()
    (output / "preview-info.json").write_text(json.dumps({"synthetic":True,"fineTuned":False,"humanListeningVerified":False,
        "source":"User-supplied OurSTREAM recording", "lines":manifest["lines"]}, ensure_ascii=False, indent=2), encoding="utf-8")
finally:
    if worker is not None and worker.poll() is None:
        worker.terminate()
        try:
            worker.wait(timeout=10)
        except subprocess.TimeoutExpired:
            worker.kill(); worker.wait()
    if "log" in locals():
        log.close()
print("Three synthetic listening samples ready. No character model has been fine-tuned.", flush=True)
