"""Verify GPU, Japanese text frontend and model startup without character recordings."""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import time
import urllib.request

parser = argparse.ArgumentParser()
parser.add_argument("--root", required=True, type=Path)
args = parser.parse_args()
root = args.root.resolve()
repository = root / "GPT-SoVITS"
sys.path.insert(0, str(repository))
sys.path.insert(0, str(repository / "GPT_SoVITS"))
import torch

report = {"ok": False, "python": sys.executable, "torch": torch.__version__, "cudaAvailable": torch.cuda.is_available()}
if not report["cudaAvailable"]:
    raise RuntimeError("CUDA GPU is not available")
report["gpu"] = torch.cuda.get_device_name(0)
report["gpuTensorCheck"] = float(torch.ones(4, device="cuda").sum()) == 4
from text.japanese import g2p

report["japaneseFrontend"] = bool(g2p("保存して。それから、寝てください。"))
from text.LangSegmenter import LangSegmenter
report["languageSegmentation"] = bool(LangSegmenter.getTexts("保存して。それから、寝てください。", "ja"))
print(json.dumps(report, ensure_ascii=False), flush=True)
logs = root / "logs"
logs.mkdir(exist_ok=True)
try:
    with urllib.request.urlopen("http://127.0.0.1:9880/openapi.json", timeout=1):
        raise RuntimeError("Port 9880 is already in use; will not touch the existing service")
except OSError:
    pass
try:
    with (logs / "model-startup.log").open("w", encoding="utf-8") as output:
        worker = subprocess.Popen([sys.executable, "-u", "api_v2.py", "-a", "127.0.0.1", "-p", "9880", "-c", str(root / "tts-madoka.yaml")],
                                  cwd=repository, stdout=output, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            deadline = time.monotonic() + 180
            while time.monotonic() < deadline and worker.poll() is None:
                try:
                    with urllib.request.urlopen("http://127.0.0.1:9880/openapi.json", timeout=2) as response:
                        schema = json.load(response)
                        report["modelServiceLoaded"] = "/tts" in schema["paths"]
                        break
                except OSError:
                    time.sleep(1)
            report["ok"] = report["gpuTensorCheck"] and report["japaneseFrontend"] and report["languageSegmentation"] and report.get("modelServiceLoaded", False)
        finally:
            if worker.poll() is None:
                worker.terminate()
                try:
                    worker.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    worker.kill()
                    worker.wait()
finally:
    (root / "environment-check.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps(report, ensure_ascii=False), flush=True)
if not report["ok"]:
    print((logs / "model-startup.log").read_text(encoding="utf-8", errors="replace")[-7000:])
    raise SystemExit(1)
