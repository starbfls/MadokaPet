"""Check decoded samples and back-transcribe them; listening quality remains a human decision."""
import json
import argparse
import os
from pathlib import Path

root = Path(r"D:\AI\MadokaVoice")
for key, relative in {"HF_HOME":"cache/huggingface", "TORCH_HOME":"cache/torch", "TEMP":"temp", "TMP":"temp"}.items():
    os.environ[key] = str(root / relative)
os.environ["HF_HUB_OFFLINE"] = "1"
import torch
handles = [os.add_dll_directory(str(Path(torch.__file__).parent / "lib"))]
os.environ["PATH"] = str(Path(torch.__file__).parent / "lib") + os.pathsep + os.environ.get("PATH", "")
import numpy as np
import soundfile as sf
from faster_whisper import WhisperModel

parser = argparse.ArgumentParser()
parser.add_argument("--directory", type=Path, default=root / "output/ourstream-madoka/preview")
args = parser.parse_args()
output = args.directory.resolve()
metadata = json.loads((output / "preview-info.json").read_text(encoding="utf-8"))
lines = metadata.get("lines", metadata.get("variants", []))
model = WhisperModel("small", device="cuda", compute_type="float16", download_root=str(root / "asr-models"), local_files_only=True)
report = {"automaticChecksOnly":True,"humanListeningVerified":False,"references":[],"generated":[]}
for name in ("calm", "dry", "support"):
    path = root / "references" / ("ourstream-" + name + ".wav")
    segments, _ = model.transcribe(str(path), language="ja", condition_on_previous_text=False, beam_size=5, vad_filter=False)
    row = {"id":name,"file":str(path),"expected":path.with_suffix(".txt").read_text(encoding="utf-8"),"asr":"".join(s.text for s in segments).strip()}
    report["references"].append(row)
    print(json.dumps(row, ensure_ascii=False), flush=True)
for line in lines:
    path = output / (line["id"] + "-listen.wav")
    samples, rate = sf.read(path)
    segments, _ = model.transcribe(str(path), language="ja", condition_on_previous_text=False, beam_size=5, vad_filter=False)
    row = {"id":line["id"],"file":str(path),"caption":line.get("displayText",line.get("caption")),"script":line.get("speechText", "".join(line.get("segments",[]))),
        "asr":"".join(s.text for s in segments).strip(),"durationSeconds":len(samples)/rate,
        "peakDbFS":float(20*np.log10(max(1e-10,np.max(np.abs(samples))))),"clippedSamples":int(np.sum(np.abs(samples)>=.999))}
    if not .2 < row["durationSeconds"] < 30 or row["clippedSamples"] != 0:
        raise RuntimeError("Invalid preview audio: " + line["id"])
    report["generated"].append(row)
    print(json.dumps(row, ensure_ascii=False), flush=True)
(output / "automatic-review.json").write_text(json.dumps(report, ensure_ascii=False, indent=2),encoding="utf-8")
text = ["# 円香日语试听＋中文字幕", "", "这是用 V2Pro 底模和参考录音生成的同人合成语音，尚未微调训练。原始视频录音保留在 input。", "", "已做本机转写交叉核对、人声分离、时长与削波检查；自动回听识别不能替代人工确认音色、发音和自然程度。", ""]
for line in lines:
    text += ["## " + line.get("displayText",line.get("caption")), "", line.get("speechText", "".join(line.get("segments",[]))), "", "试听：" + line["id"] + ".mp3", ""]
text += ["后续请比较哪一句最接近你心里的円香，以及是否有金属感、配乐残留、口齿不清或不自然停顿。确认后再选参考、调整或微调，并装入桌宠语音包。"]
(output / "LISTEN.md").write_text("\n".join(text), encoding="utf-8")
