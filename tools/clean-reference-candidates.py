"""Use GPT-SoVITS's bundled UVR implementation on short reference contexts only."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import urllib.request

root = Path(r"D:\AI\MadokaVoice")
os.environ["TEMP"] = os.environ["TMP"] = str(root / "temp")
os.environ["TORCH_HOME"] = str(root / "cache/torch")
repository = root / "GPT-SoVITS"
spec = importlib.util.spec_from_file_location("downloads", Path(__file__).with_name("download-voice-models.py"))
downloads = importlib.util.module_from_spec(spec)
spec.loader.exec_module(downloads)
metadata = downloads.api("https://huggingface.co/api/models/lj1995/VoiceConversionWebUI/tree/main/uvr5_weights")
entry = next(row for row in metadata if row["path"] == "uvr5_weights/HP2_all_vocals.pth")
weight = repository / entry["path"].replace("uvr5_weights/", "tools/uvr5/uvr5_weights/")
downloads.download("https://huggingface.co/lj1995/VoiceConversionWebUI/resolve/main/uvr5_weights/HP2_all_vocals.pth", weight, entry["size"], entry.get("lfs", {}).get("oid"))
sys.path.insert(0, str(repository / "tools/uvr5"))
import torch
from vr import AudioPre

torch.set_num_threads(4)
separator = AudioPre(10, str(weight), "cuda", True)
review = root / "output/ourstream-madoka/shortlist/reference-review.json"
data = json.loads(review.read_text(encoding="utf-8"))
output = review.parent / "separation"
output.mkdir(exist_ok=True)
ffmpeg = repository / "ffmpeg.exe"
references = root / "references"
for row in data["candidates"]:
    context = output / (row["id"] + "-context.wav")
    start = max(0, row["start"] - 2)
    duration = row["end"] - start + 2
    subprocess.run([str(ffmpeg), "-hide_banner", "-loglevel", "error", "-y", "-ss", str(start), "-i", str(root / "input/videoplayback.m4a"),
                    "-t", str(duration), "-vn", "-ac", "2", "-ar", "44100", "-c:a", "pcm_s16le", str(context)], check=True)
    separator._path_audio_(str(context), ins_root=str(output / "background"), vocal_root=str(output / "vocals"), format="wav")
    stem = output / "vocals" / ("vocal_" + context.name + "_10.wav")
    reference = references / ("ourstream-" + row["id"] + ".wav")
    subprocess.run([str(ffmpeg), "-hide_banner", "-loglevel", "error", "-y", "-ss", str(row["start"] - start), "-i", str(stem),
                    "-t", str(row["end"] - row["start"]), "-ac", "1", "-ar", "44100", "-c:a", "pcm_s16le", str(reference)], check=True)
    reference.with_suffix(".txt").write_text(row["draftText"], encoding="utf-8")
    row["processedReference"] = str(reference)
    print("Prepared separated reference: " + row["id"], flush=True)
data["separationModel"] = {"name": "HP2_all_vocals", "sha256": downloads.digest(weight)}
data["humanListeningVerified"] = False
(references / "ourstream-reference-info.json").write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
