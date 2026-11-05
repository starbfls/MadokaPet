"""Slice user recordings on pauses, retaining exact original-file timestamps and blank labels."""
import argparse
import csv
import hashlib
import json
import os
from pathlib import Path
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--root", type=Path, default=Path(r"D:\AI\MadokaVoice"))
parser.add_argument("--output-name", default="madoka1_madoka4_20261103")
parser.add_argument("--analyze-only", action="store_true")
parser.add_argument("--reviewed-ranges", type=Path, help="Optional pause-reviewed source ranges in seconds, keyed by source stem")
args = parser.parse_args()
root = args.root.resolve()
output = (root / "segments" / args.output_name).resolve()
if root.drive.upper() != "D:" or root / "segments" not in output.parents:
    parser.error("Output must be inside D: MadokaVoice/segments")
for key, relative in {"HF_HOME":"cache/huggingface", "TORCH_HOME":"cache/torch", "TEMP":"temp", "TMP":"temp"}.items():
    os.environ[key] = str(root / relative)
os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["TRANSFORMERS_OFFLINE"] = "1"
import numpy as np
import soundfile as sf
import torch
from faster_whisper import WhisperModel
from faster_whisper.vad import get_speech_timestamps, VadOptions

handles = [os.add_dll_directory(str(Path(torch.__file__).parent / "lib"))]
os.environ["PATH"] = str(Path(torch.__file__).parent / "lib") + os.pathsep + os.environ.get("PATH", "")
analysis = output / "_analysis"
analysis.mkdir(parents=True, exist_ok=True)
ffmpeg = root / "GPT-SoVITS/ffmpeg.exe"
ffprobe = root / "GPT-SoVITS/ffprobe.exe"
model = None
reviewed = json.loads(args.reviewed_ranges.read_text(encoding="utf-8")) if args.reviewed_ranges else {}


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def clock(seconds):
    millis = round(seconds * 1000)
    minutes, rest = divmod(millis, 60000)
    return f"{minutes:02d}:{rest//1000:02d}.{rest%1000:03d}"


def split_long(start, end, fine, words):
    """Split only at actual short pauses or word gaps, never a fixed time cutoff."""
    if end - start <= 9.5:
        return [(start, end)]
    pauses = []
    for left, right in zip(fine, fine[1:]):
        a, b = left["end"] / 16000, right["start"] / 16000
        if b - a >= .095:
            pauses.append(((a+b)/2, b-a))
    for left, right in zip(words, words[1:]):
        a, b = left["end"], right["start"]
        if b - a >= .10:
            pauses.append(((a+b)/2, b-a))
    possible = [(p, gap) for p, gap in pauses if start + 2.8 <= p <= min(start + 8.3, end - 1.5)]
    if not possible:
        return [(start, end)]
    point, _ = max(possible, key=lambda item: min(item[1], .8)*5 - abs(item[0]-start-5.8)*.12)
    return [(start, point)] + split_long(point, end, fine, words)


all_rows = []
sources = []
for name in ("madoka1", "madoka4"):
    source = root / "input" / (name + ".m4a")
    source_hash = sha256(source)
    cache = analysis / (name + "-analysis.json")
    decoded = analysis / (name + "-source.wav")
    if cache.exists():
        data = json.loads(cache.read_text(encoding="utf-8"))
        if data["sha256"] != source_hash:
            raise RuntimeError("Input changed; use a new output folder")
    else:
        metadata = json.loads(subprocess.check_output([str(ffprobe), "-v", "error", "-show_format", "-show_streams", "-of", "json", str(source)]))
        subprocess.run([str(ffmpeg), "-hide_banner", "-loglevel", "error", "-y", "-i", str(source), "-vn", "-ac", "1", "-ar", "44100", "-c:a", "pcm_s16le", str(decoded)], check=True)
        low = analysis / (name + "-16k.wav")
        subprocess.run([str(ffmpeg), "-hide_banner", "-loglevel", "error", "-y", "-i", str(decoded), "-ar", "16000", str(low)], check=True)
        audio, rate = sf.read(low, dtype="float32")
        main = get_speech_timestamps(audio, VadOptions(threshold=.35, min_speech_duration_ms=100, min_silence_duration_ms=450, speech_pad_ms=0))
        fine = get_speech_timestamps(audio, VadOptions(threshold=.35, min_speech_duration_ms=60, min_silence_duration_ms=100, speech_pad_ms=0))
        if model is None:
            model = WhisperModel("small", device="cuda", compute_type="float16", download_root=str(root / "asr-models"), local_files_only=True, cpu_threads=4)
        print("Analyzing pause/word boundaries: " + name, flush=True)
        segments, _ = model.transcribe(str(low), language="ja", condition_on_previous_text=False, beam_size=5,
            word_timestamps=True, vad_filter=True, vad_parameters={"min_silence_duration_ms":350,"speech_pad_ms":180})
        words, drafts = [], []
        for segment in segments:
            drafts.append({"start":segment.start,"end":segment.end,"text":segment.text})
            words.extend({"start":w.start,"end":w.end,"text":w.word,"probability":w.probability} for w in segment.words or [])
        data = {"sha256":source_hash,"source":str(source),"metadata":metadata,"mainVad":main,"fineVad":fine,"words":words,"asrForBoundaryReviewOnly":drafts}
        cache.write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding="utf-8")
    info = sf.info(decoded)
    duration = info.frames / info.samplerate
    groups = [[x["start"]/16000, x["end"]/16000] for x in data["mainVad"]]
    recovered = []
    # Quiet syllables can escape VAD. Recover short aligned phrases when a confident
    # word lies outside the padded VAD intervals (do not trust stretched timestamps).
    for word in data["words"]:
        midpoint = (word["start"]+word["end"])/2
        if word["probability"] <= .75 or not .035 <= word["end"]-word["start"] <= 1.2:
            continue
        if any(a-.18<=midpoint<=b+.22 for a,b in groups):
            continue
        parents = [s for s in data["asrForBoundaryReviewOnly"] if s["start"]<=midpoint<=s["end"] and s["end"]-s["start"]<=9.5]
        if parents:
            span = [parents[0]["start"], parents[0]["end"]]
            groups.append(span); recovered.append(span)
    groups.sort()
    unions = []
    for start,end in groups:
        if unions and start<=unions[-1][1]:
            unions[-1][1] = max(unions[-1][1],end)
        else:
            unions.append([start,end])
    groups = unions
    # Group very short adjacent utterances without joining across long silences.
    merged = []
    for start, end in groups:
        if merged and start-merged[-1][1] <= 1.3 and end-merged[-1][0] <= 7.7 and (end-start < 1.45 or merged[-1][1]-merged[-1][0] < 2.6):
            merged[-1][1] = end
        else:
            merged.append([start,end])
    pieces = []
    for start, end in merged:
        pieces.extend(split_long(start,end,data["fineVad"],data["words"]))
    padded = []
    for i, (start,end) in enumerate(pieces):
        previous = pieces[i-1][1] if i else 0
        following = pieces[i+1][0] if i+1<len(pieces) else duration
        begin = start - min(.18, max(0,(start-previous)/2))
        finish = end + min(.22, max(0,(following-end)/2))
        begin = max(0,round(begin*44100)/44100)
        finish = min(duration,round(finish*44100)/44100)
        # Refuse to put a cut inside a confidently aligned voiced word.
        crossing = [w for w in data["words"] if w["probability"]>=.8 and .035<=w["end"]-w["start"]<=1.2 and (w["start"]+.04<begin<w["end"]-.04 or w["start"]+.04<finish<w["end"]-.04)]
        notes = []
        if finish-begin < 3:
            notes.append("短句，保留原样")
        if finish-begin > 9.5:
            notes.append("长句，待按原文复核")
        if crossing:
            notes.append("边界待复核")
        padded.append({"start":begin,"end":finish,"notes":notes})
    if name in reviewed:
        padded = []
        previous_end = 0
        for begin,finish in reviewed[name]:
            if not 0<=begin<finish<=duration or begin<previous_end:
                raise RuntimeError("Invalid reviewed source range")
            begin,finish = round(begin*44100)/44100,round(finish*44100)/44100
            previous_end = finish
            notes = ["短句，保留原样"] if finish-begin<3 else []
            if finish-begin>9.5:
                notes.append("长句，待按原文复核")
            padded.append({"start":begin,"end":finish,"notes":notes})
    directory = output / name
    if not args.analyze_only:
        if directory.exists() and any(directory.iterdir()):
            raise RuntimeError("Already exported: use a new output folder to preserve existing labels")
        directory.mkdir(exist_ok=True)
    for i, row in enumerate(padded,1):
        identifier = f"{name}_{i:03d}"
        target = directory / (identifier + ".wav")
        start_frame, end_frame = round(row["start"]*44100), round(row["end"]*44100)
        if not args.analyze_only:
            with sf.SoundFile(decoded) as audio:
                audio.seek(start_frame)
                clip = audio.read(end_frame-start_frame, dtype="int16")
            sf.write(target, clip, 44100, subtype="PCM_16")
            if sf.info(target).frames != end_frame-start_frame:
                raise RuntimeError("Exported duration mismatch: " + identifier)
        words = [w for w in data["words"] if row["start"]<= (w["start"]+w["end"])/2 <row["end"]]
        if not words:
            row["notes"].append("未识别到文字，请确认是否人声")
        all_rows.append({"id":identifier,"source":source.name,"startSeconds":row["start"],"endSeconds":row["end"],
            "durationSeconds":(end_frame-start_frame)/44100,"timeRange":clock(row["start"])+"–"+clock(row["end"]),
            "file":str(target),"japaneseText":"","notes":"；".join(row["notes"]),
            "boundaryReviewDraft":"".join(w["text"] for w in words)})
    uncovered = sum(max(0, min(s["end"]/16000,p["end"])-max(s["start"]/16000,p["start"])) for s in data["mainVad"] for p in padded)
    expected = sum((s["end"]-s["start"])/16000 for s in data["mainVad"])
    if abs(uncovered-expected)>.003:
        raise RuntimeError("Detected speech coverage mismatch")
    if sha256(source)!=source_hash:
        raise RuntimeError("Source integrity check failed")
    sources.append({"file":source.name,"sha256":source_hash,"durationSeconds":duration,"clips":len(padded),
        "detectedSpeechSeconds":expected,"coveredDetectedSpeechSeconds":uncovered,"asrRecoveredIntervals":recovered,"originalUnchanged":True})
    print(json.dumps(sources[-1],ensure_ascii=False),flush=True)

report = {"sources":sources,"clips":all_rows,"timestampsReferToOriginalAudio":True,"transcriptsProvidedByUser":False,
    "audioProcessing":"Pause-based cuts, PCM16 mono 44.1kHz, original speed and gain; no separation/denoise/training.",
    "humanListeningVerified":False}
(analysis / "proposed-cuts.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")
if reviewed:
    (analysis / "reviewed-ranges.json").write_text(json.dumps(reviewed,ensure_ascii=False,indent=2),encoding="utf-8")
if args.analyze_only:
    print("Analysis only; inspect proposed-cuts.json before export.",flush=True)
    raise SystemExit(0)
# Keep automatic guesses out of the authoritative transcript template.
public_rows = [{k:v for k,v in row.items() if k!="boundaryReviewDraft"} for row in all_rows]
(output / "index.json").write_text(json.dumps({**report,"clips":public_rows},ensure_ascii=False,indent=2),encoding="utf-8")
with (output / "index.csv").open("w",encoding="utf-8-sig",newline="") as destination:
    writer = csv.writer(destination)
    writer.writerow(["编号","原文件","开始秒","结束秒","原音频时间段","时长秒","日文原文","备注","音频文件"])
    for row in all_rows:
        writer.writerow([row["id"],row["source"],f'{row["startSeconds"]:.3f}',f'{row["endSeconds"]:.3f}',row["timeRange"],f'{row["durationSeconds"]:.3f}',"",row["notes"],row["file"]])
document = ["# 音频切分时间对照表","","所有时间均相对于对应的原始 m4a 文件，从 0 秒起算。原文件保留不变；短片段保留语速和音量，仅转为单声道 WAV。","","日文原文由你填写。自动识别仅辅助找边界，未作为训练标注。短句不为凑时长强行拉长；有标记的边界和长句可在提供原文后调整。",""]
for source in sources:
    document += ["## "+source["file"],"",f'原长 {source["durationSeconds"]:.3f} 秒；切分 {source["clips"]} 段。',"","| 编号 | 开始秒 | 结束秒 | 时间段 | 时长 | 备注 |","| --- | ---: | ---: | --- | ---: | --- |"]
    for row in all_rows:
        if row["source"]==source["file"]:
            document.append(f'| [{row["id"]}]({Path(row["file"]).as_posix()}) | {row["startSeconds"]:.3f} | {row["endSeconds"]:.3f} | {row["timeRange"]} | {row["durationSeconds"]:.3f}s | {row["notes"]} |')
    document.append("")
(output / "时间对照表.md").write_text("\n".join(document),encoding="utf-8")
template = ["# 按编号在冒号后填写该 WAV 实际说出的日文；不确定的可留空或备注。","# 每段时间相对对应原始 m4a。请以实际听到的内容为准。",""]
for row in all_rows:
    template += [f'# {row["source"]} {row["startSeconds"]:.3f}–{row["endSeconds"]:.3f} 秒 ({row["timeRange"]})',row["id"]+": ",""]
(output / "日文原文填写.txt").write_text("\n".join(template),encoding="utf-8-sig")
(output / "checks.json").write_text(json.dumps({"ok":True,"totalClips":len(all_rows),"sourceFilesPreserved":True,"sampleRate":44100,"channels":1,"subtype":"PCM_16",
    "clipsNeedingReview":[r["id"] for r in all_rows if "待复核" in r["notes"] or "待按原文" in r["notes"] or "未识别" in r["notes"]]},ensure_ascii=False,indent=2),encoding="utf-8")
print("Exported "+str(len(all_rows))+" clips and blank transcription templates to "+str(output),flush=True)
