"""Record user transcripts with provenance; preserve numbering conflicts for review."""
import argparse
import csv
import io
import json
from pathlib import Path
import re
import shutil

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--directory", type=Path, required=True)
parser.add_argument("--batch", type=Path, required=True)
args = parser.parse_args()
directory = args.directory.resolve(strict=True)
batch = json.loads(args.batch.read_text(encoding="utf-8"))
if not re.fullmatch(r"[a-zA-Z0-9_-]+",batch["batchId"]):
    parser.error("Invalid batch name")
entries = batch["entries"]
index_path = directory / "index.json"
index = json.loads(index_path.read_text(encoding="utf-8"))
lookup = {row["id"]:row for row in index["clips"]}
if len({row["matchedId"] for row in entries})!=len(entries):
    raise ValueError("Two transcripts cannot map to one clip")
for entry in entries:
    row = lookup[entry["matchedId"]]
    if row.get("japaneseText") and row["japaneseText"]!=entry["text"]:
        raise ValueError("Existing transcript differs; will not overwrite " + row["id"])
    path = Path(row["file"]).with_suffix(".txt")
    if directory not in path.resolve().parents:
        raise ValueError("Clip path is outside the supplied directory")
    if path.exists() and path.read_text(encoding="utf-8-sig").strip()!=entry["text"].strip():
        raise ValueError("Existing sidecar differs; will not overwrite " + str(path))
with (directory / "index.csv").open(encoding="utf-8-sig",newline="") as source:
    reader = csv.DictReader(source); fieldnames=reader.fieldnames; csv_rows=list(reader)
csv_lookup = {row["编号"]:row for row in csv_rows}
template_path = directory / "日文原文填写.txt"
template = template_path.read_text(encoding="utf-8-sig")
for entry in entries:
    identifier = entry["matchedId"]
    if csv_lookup[identifier]["日文原文"] and csv_lookup[identifier]["日文原文"]!=entry["text"]:
        raise ValueError("CSV transcript differs: " + identifier)
    pattern = re.compile(r"(?m)^"+re.escape(identifier)+r":[^\n]*(?:\n[ \t]+[^\n]*)*")
    match = pattern.search(template)
    if not match:
        raise ValueError("Template ID not found: " + identifier)
    expected = identifier+": "+entry["text"].replace("\n","\n    ")
    if match.group().strip()!=identifier+":" and match.group()!=expected:
        raise ValueError("Template already contains different text: " + identifier)
    template = template[:match.start()] + expected + template[match.end():]
annotations = directory / "annotations"
backups = annotations / "backups" / batch["batchId"]
backups.mkdir(parents=True,exist_ok=True)
for path in (index_path,directory/"index.csv",template_path):
    if not (backups/path.name).exists():
        shutil.copy2(path,backups/path.name)
(annotations/(batch["batchId"]+"-as-submitted.json")).write_text(json.dumps(batch,ensure_ascii=False,indent=2),encoding="utf-8")
for entry in entries:
    row = lookup[entry["matchedId"]]
    row["japaneseText"] = entry["text"]
    remapped = entry["submittedId"]!=entry["matchedId"]
    confirmed = batch.get("confirmedByUser",False)
    status = "user_confirmed" if confirmed else "numbering_review_required" if remapped else "user_supplied"
    row["transcriptStatus"] = status
    row["submittedId"] = entry["submittedId"]
    row["transcriptBatch"] = batch["batchId"]
    if confirmed:
        row["transcriptConfirmedByUser"] = True
        row["confirmationMethod"] = entry.get("confirmationMethod",batch.get("confirmationMethod","user_message"))
        if row.get("asrDraftStatus"):
            row["asrDraftStatus"] = "resolved_user_confirmed"
    note = "用户已确认原文" if confirmed else "用户原文" if not remapped else "原文来自用户"+entry["submittedId"]+"，按内容初步对齐，编号待确认"
    if note not in row["notes"]:
        row["notes"] = "；".join(filter(None,[row["notes"],note]))
    if row["id"]=="madoka1_002":
        row["pronunciationReview"] = "原文保留283；训练前核对实际读音，必要时另建读音标注，不改写用户原文。"
    Path(row["file"]).with_suffix(".txt").write_text(entry["text"],encoding="utf-8")
    csv_lookup[row["id"]]["日文原文"] = entry["text"]
    csv_lookup[row["id"]]["备注"] = row["notes"]
index["transcriptsProvidedByUser"] = True
index["transcriptCounts"] = {"received":sum(bool(r.get("japaneseText")) for r in index["clips"]),
    "numberingReviewRequired":sum(r.get("transcriptStatus")=="numbering_review_required" for r in index["clips"]),
    "machineDraftsAwaitingReview":sum(r.get("asrDraftStatus")=="machine_draft_awaiting_user" for r in index["clips"]),
    "remainingUntranscribed":sum(not r.get("japaneseText") for r in index["clips"])}
index_path.write_text(json.dumps(index,ensure_ascii=False,indent=2),encoding="utf-8")
with (directory/"index.csv").open("w",encoding="utf-8-sig",newline="") as target:
    writer = csv.DictWriter(target,fieldnames=fieldnames); writer.writeheader(); writer.writerows(csv_rows)
template_path.write_text(template,encoding="utf-8-sig")
document = ["# "+batch.get("reviewTitle","用户原文与切片对齐记录"),"",batch.get("reviewIntro","按切片编号收录原文，保留用字、标点及换行。"),"","| 切片文件编号 | 原文件时间（秒） | 用户提交编号 | 原文 | 状态 |","| --- | --- | --- | --- | --- |"]
for entry in sorted(entries,key=lambda e:e["matchedId"]):
    row = lookup[entry["matchedId"]]
    text = entry["text"].replace("\n","<br>")
    label = "编号待确认" if row["transcriptStatus"]=="numbering_review_required" else "用户已确认" if row.get("transcriptConfirmedByUser") else "已收原文"
    document.append(f'| {row["id"]} | {row["startSeconds"]:.3f}–{row["endSeconds"]:.3f} | {entry["submittedId"]} | {text} | {label} |')
(annotations/(batch["batchId"]+"-review.md")).write_text("\n".join(document),encoding="utf-8")
print(json.dumps(index["transcriptCounts"],ensure_ascii=False))
