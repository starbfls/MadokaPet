"""Prepare readable ASR drafts with explicit editorial changes, never confirmed labels."""
import csv
import hashlib
import json
from pathlib import Path

directory=Path(r"D:\AI\MadokaVoice\segments\madoka1_madoka4_20261103")
annotations=directory/"annotations"
index_path=directory/"index.json"
index=json.loads(index_path.read_text(encoding="utf-8"))
evidence=json.loads((annotations/"madoka1_011-023-asr-raw.json").read_text(encoding="utf-8"))
drafts=[
    (11,"どういう基準で人を見ているのですか？ 見た目？ 性格？","同音字整理：正確→性格。"),
    (12,"よく分かりました。信憑性ゼロ、ということが。","重点复听：信憑性。两个模型都写成近音词，按语境整理，尚待确认。"),
    (13,"ありがとうございました。もう結構です。","两模型内容一致，标点为整理。"),
    (14,"最後に名刺だけいただいても。","同音字整理：名詞／目指→名刺；未补写录音中未识别到的后半句。"),
    (15,"アイドル志望というのは嘘です。","同音字整理：死亡／シボー→志望。"),
    (16,"私の幼馴染が、そちらに所属することになりまして。","两模型内容一致，标点为整理。"),
    (17,"騙されてないか確かめに来たんです。","两模型内容一致。"),
    (18,"あくどい芸能事務所も、たくさんあるようですから。","近音字整理：悪怒い／悪戸い→あくどい；あるよう采用base识别。"),
    (19,"素晴らしいモットーですね。口だけなら、何とでも。","重点复听：モットー。机器输出モッド／もっと，按语境整理，尚待确认。"),
    (20,"そろそろ失礼します。今後、何かあったらすぐに連絡しますから。","两模型主要内容一致；base尾部重复字符为识别异常，未采用。"),
    (21,"名刺の電話番号に。","同音字整理：名詞→名刺。"),
    (22,"ふざけないでください。近寄らないで。","重点复听：近寄らないで。small与base后半句有分歧，暂采用small。"),
    (23,"分かりました。そういうことであれば、騙されてあげます。少しだけ。","两模型内容一致，汉字与标点为整理。")
]
lookup={r["id"]:r for r in index["clips"]}
reviewed=[]
for number,text,note in drafts:
    identifier=f"madoka1_{number:03d}"
    row=lookup[identifier]
    if row.get("japaneseText"):
        raise RuntimeError("Already has a user transcript; will not replace it: "+identifier)
    assert hashlib.sha256(Path(row["file"]).read_bytes()).hexdigest()==evidence["audioHashes"][identifier]
    row["asrDraft"]=text
    row["asrDraftStatus"]="machine_draft_awaiting_user"
    row["asrDraftEditingNote"]=note
    row["asrDraftHumanListeningVerified"]=False
    reviewed.append({"id":identifier,"startSeconds":row["startSeconds"],"endSeconds":row["endSeconds"],
        "draftText":text,"note":note,"userConfirmed":False,"originalAudio":row["file"],
        "listeningCopy":str(annotations/"madoka1-remaining-listen"/(identifier+".mp3"))})
index_path.write_text(json.dumps(index,ensure_ascii=False,indent=2),encoding="utf-8")
(annotations/"madoka1_011-023_转写初稿.json").write_text(json.dumps({"status":"awaiting_user_review","humanListeningVerified":False,"clips":reviewed},ensure_ascii=False,indent=2),encoding="utf-8")
document=["# madoka1 011–023 转写初稿（待校对）","","来自两个本地识别模型，并整理明显同音字与标点；不代表人工听写已确认。原始识别结果保留在 asr-raw.json 和自动转写对照表中。","","试听链接是原始切片的 MP3 副本，不是重新合成的声音。012、019、022 建议重点复听。日文原文栏仍留空，确认后才录入正式标注。","","| 编号 | 原音频秒数 | 待校对日文 | 核对备注 | 原音试听 |","| --- | --- | --- | --- | --- |"]
plain=["# madoka1 011–023 转写初稿，尚未确认。可直接修改后发回。","# 012、019、022 建议重点复听。",""]
for r in reviewed:
    document.append(f'| {r["id"]} | {r["startSeconds"]:.3f}–{r["endSeconds"]:.3f} | {r["draftText"]} | {r["note"]} | [原音]({Path(r["listeningCopy"]).as_posix()}) |')
    plain.extend([f'# {r["startSeconds"]:.3f}–{r["endSeconds"]:.3f} 秒',r["id"]+": "+r["draftText"],""])
(annotations/"madoka1_011-023_转写初稿.md").write_text("\n".join(document),encoding="utf-8")
(annotations/"madoka1_011-023_转写待校对.txt").write_text("\n".join(plain),encoding="utf-8-sig")
with (annotations/"madoka1_011-023_转写待校对.csv").open("w",encoding="utf-8-sig",newline="") as target:
    writer=csv.writer(target);writer.writerow(["编号","开始秒","结束秒","转写初稿（未确认）","校正后的日文原文","备注"])
    for r in reviewed:
        writer.writerow([r["id"],f'{r["startSeconds"]:.3f}',f'{r["endSeconds"]:.3f}',r["draftText"],"",r["note"]])
assert sum(bool(r.get("japaneseText")) for r in index["clips"])==10
assert sum(r.get("transcriptStatus")=="numbering_review_required" for r in index["clips"])==0
assert len(reviewed)==13 and all(Path(r["listeningCopy"]).is_file() for r in reviewed)
print("Saved 13 edited machine drafts; existing 10 user transcripts preserved; original audio unchanged.")
