"""Make offline, explicitly unverified ASR drafts for madoka1 clips 011–023."""
import csv
import gc
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess

root = Path(r"D:\AI\MadokaVoice")
directory = root / "segments/madoka1_madoka4_20261103"
annotations = directory / "annotations"
for key,relative in {"HF_HOME":"cache/huggingface","TORCH_HOME":"cache/torch","TEMP":"temp","TMP":"temp"}.items():
    os.environ[key]=str(root/relative)
os.environ["HF_HUB_OFFLINE"]="1"
os.environ["TRANSFORMERS_OFFLINE"]="1"
import torch
handles=[os.add_dll_directory(str(Path(torch.__file__).parent/"lib"))]
os.environ["PATH"]=str(Path(torch.__file__).parent/"lib")+os.pathsep+os.environ.get("PATH","")
from faster_whisper import WhisperModel

index_path=directory/"index.json"
index=json.loads(index_path.read_text(encoding="utf-8"))
rows=[r for r in index["clips"] if r["id"].startswith("madoka1_") and 11<=int(r["id"].rsplit("_",1)[1])<=23]
assert len(rows)==13
hashes={r["id"]:hashlib.sha256(Path(r["file"]).read_bytes()).hexdigest() for r in rows}
cache=annotations/"madoka1_011-023-asr-raw.json"
evidence=json.loads(cache.read_text(encoding="utf-8")) if cache.exists() else {"audioHashes":hashes,"models":{}}
if evidence["audioHashes"]!=hashes:
    raise RuntimeError("Audio changed; preserve the existing draft and use a new ASR batch")
for name in ("small","base"):
    if name in evidence["models"] and len(evidence["models"][name])==len(rows):
        continue
    print("Transcribing original cuts with local "+name+" model",flush=True)
    model=WhisperModel(name,device="cuda",compute_type="float16",download_root=str(root/"asr-models"),local_files_only=True,cpu_threads=4)
    results={}
    for row in rows:
        segments,_=model.transcribe(row["file"],language="ja",beam_size=5,temperature=0,condition_on_previous_text=False,
            vad_filter=False,word_timestamps=True,initial_prompt="日本語の会話。アイドル、283プロダクション、オーディション、スカウト、幼馴染、事務所。")
        parts=[]
        for s in segments:
            parts.append({"start":s.start,"end":s.end,"text":s.text,"avgLogprob":s.avg_logprob,"noSpeechProb":s.no_speech_prob,
                "words":[{"start":w.start,"end":w.end,"text":w.word,"probability":w.probability} for w in s.words or []]})
        results[row["id"]]={"text":"".join(p["text"] for p in parts).strip(),"segments":parts}
        print(row["id"]+" ["+name+"] "+results[row["id"]]["text"],flush=True)
    evidence["models"][name]=results
    cache.write_text(json.dumps(evidence,ensure_ascii=False,indent=2),encoding="utf-8")
    del model
    gc.collect();torch.cuda.empty_cache()

# The user confirmed the earlier proposed numbering; keep submitted IDs as provenance.
backups=annotations/"backups/numbering-confirmed-and-asr-drafts"
backups.mkdir(parents=True,exist_ok=True)
with (directory/"index.csv").open(encoding="utf-8-sig",newline="") as source:
    reader=csv.DictReader(source);fieldnames=reader.fieldnames;csv_rows=list(reader)
for path in (index_path,directory/"index.csv",annotations/"madoka1-first-ten-review.md"):
    if not (backups/path.name).exists():
        shutil.copy2(path,backups/path.name)
confirmed=[]
for row in index["clips"]:
    if row.get("transcriptStatus")=="numbering_review_required" and row["id"] in {"madoka1_007","madoka1_008","madoka1_009","madoka1_010"}:
        row["transcriptStatus"]="user_confirmed_alignment"
        row["notes"]=row["notes"].replace("按内容初步对齐，编号待确认","按内容对齐，用户已确认编号")
        for item in csv_rows:
            if item["编号"]==row["id"]:
                item["备注"]=row["notes"]
        confirmed.append(row["id"])
for row in rows:
    text=evidence["models"]["small"][row["id"]]["text"]
    row["asrDraft"]=text
    row["asrDraftStatus"]="machine_draft_awaiting_user"
    row["asrDraftAlternatives"]={name:evidence["models"][name][row["id"]]["text"] for name in ("small","base")}
index["transcriptCounts"]={"received":sum(bool(r.get("japaneseText")) for r in index["clips"]),
    "numberingReviewRequired":sum(r.get("transcriptStatus")=="numbering_review_required" for r in index["clips"]),
    "machineDraftsAwaitingReview":sum(r.get("asrDraftStatus")=="machine_draft_awaiting_user" for r in index["clips"])}
index_path.write_text(json.dumps(index,ensure_ascii=False,indent=2),encoding="utf-8")
with (directory/"index.csv").open("w",encoding="utf-8-sig",newline="") as target:
    writer=csv.DictWriter(target,fieldnames=fieldnames);writer.writeheader();writer.writerows(csv_rows)
review=annotations/"madoka1-first-ten-review.md"
text=review.read_text(encoding="utf-8").replace("007–010 存在编号错位，以下按既有切片的时间与内容初步对齐，尚待用户确认。","007–010 的编号对应关系已由用户在对话中确认，以下按既有切片对齐。").replace("编号待确认","用户已确认编号")
review.write_text(text,encoding="utf-8")
(annotations/"madoka1-numbering-confirmation.json").write_text(json.dumps({"userConfirmed":True,"userMessage":"这四条是对的。", "clipIds":["madoka1_007","madoka1_008","madoka1_009","madoka1_010"]},ensure_ascii=False,indent=2),encoding="utf-8")
listen=annotations/"madoka1-remaining-listen"
listen.mkdir(exist_ok=True)
for row in rows:
    target=listen/(row["id"]+".mp3")
    if not target.exists():
        subprocess.run([str(root/"GPT-SoVITS/ffmpeg.exe"),"-hide_banner","-loglevel","error","-i",row["file"],"-c:a","libmp3lame","-b:a","128k",str(target)],check=True)
    assert hashlib.sha256(Path(row["file"]).read_bytes()).hexdigest()==hashes[row["id"]]
document=["# madoka1 011–023 自动转写对照","","这是本地两个识别模型的初稿，不是人工确认原文；没有填入正式日文标注或训练清单。试听链接播放原切片的 MP3 副本，不是合成声音。","","| 编号 | 原文件秒数 | small 初稿 | base 对照 | 原音试听 |","| --- | --- | --- | --- | --- |"]
for row in rows:
    a=evidence["models"]["small"][row["id"]]["text"]
    b=evidence["models"]["base"][row["id"]]["text"]
    document.append(f'| {row["id"]} | {row["startSeconds"]:.3f}–{row["endSeconds"]:.3f} | {a} | {b} | [原音]({(listen/(row["id"]+".mp3")).as_posix()}) |')
(annotations/"madoka1_011-023_自动转写对照.md").write_text("\n".join(document),encoding="utf-8")
print(json.dumps(index["transcriptCounts"],ensure_ascii=False),flush=True)
