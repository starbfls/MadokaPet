"""Readable madoka4 drafts with explicit editorial notes, pending user confirmation."""
import hashlib
import json
from pathlib import Path

directory = Path(r'D:\AI\MadokaVoice\segments\madoka1_madoka4_20261103')
annotations = directory / 'annotations'
index_path = directory / 'index.json'
index_bytes = index_path.read_bytes()
index = json.loads(index_bytes)
evidence = json.loads((annotations / 'madoka4_001-021-asr-raw.json').read_text(encoding='utf-8'))
drafts = [
    (1, '今日の感想ですか？', '两个模型文字一致；标点整理。'),
    (2, '強いて言うなら、もっと居心地のいい控え室がよかったですね。', '重点核对：句首按近音整理为「強いて言うなら」；居心地／控え室为同音字整理，非人工听写确认。'),
    (3, '空気の話です。', '两个模型一致。'),
    (4, '手の震えが止まらない子。何度も深呼吸している子。', '采用 small；base 将「深呼吸」识别成「心呼吸」。'),
    (5, 'オーディションが終わった後、大声で泣き出す子もいましたね。', '重点核对：「大声で泣き出す子も」采用 small，base 有近音差异。'),
    (6, '失敗した。悔しい。情けないって。', '两模型读音接近；汉字、标点整理。'),
    (7, 'まだ結果も出ていないのに……', '两模型文字一致；句尾省略号待按原字幕核对。'),
    (8, 'さすが、難なく正解ということで。', '重点核对：「なんなく」暂写「難なく」；未采用 base 尾部的「ボタンでや」候选，不补写未识别内容。'),
    (9, '本当に？', '重点核对：仅 0.878 秒，两模型均给出「本当に」，但无语音概率偏高，仍须确认是否为円香完整人声。'),
    (10, '本当にそう思ってます？それ、あなたの本心ですか？', '本審→本心，同音字整理；未采用 base 末尾异常的「さぁ、さぁ」。'),
    (11, 'あなたがどう思っているか聞いただけですから。', '两个模型主体一致；未采用 base 尾部大量重复的「はぁ」。'),
    (12, '前に見たアイドル、覚えてますか？', '两个模型文字一致；标点整理。'),
    (13, 'そうです。あの安っぽい笑顔で歌っていた人。今日のオーディションにいました。', '两个模型文字一致；句读待按原文核对。'),
    (14, '控え室で泣いていたのは、その子です。', '采用 small；base 的「控え出」按同音整理为「控え室」。'),
    (15, '通過したんですか？', '两个模型一致。'),
    (16, 'それは何よりです。あなたの思い通りにならなくて。', '两个模型文字一致；何より汉字整理。'),
    (17, 'そうですね。他の子なら、大喜びしてるでしょうし。', '重点核对：「大喜び」采用 small，base 输出「お喜び」。'),
    (18, 'そんなことは……', '重点核对：两个模型文字一致，句尾语气和标点不确定；保留未完表达，不补字。'),
    (19, '嫌ですね。全てを評価されたいとか思っていないので。', '两模型主要文字一致；「いや」暂写「嫌」，汉字与句读待核对。'),
    (20, 'この先の審査はさらに厳しくなるんでしょうし。', '两个模型一致。'),
    (21, '私はもう……', '重点核对：仅 1.39 秒，采用 small 的一次「私はもう」；base 重复异常，确认句子是否本来未说完。'),
]
lookup = {r['id']: r for r in index['clips']}
review = []
for number, text, note in drafts:
    identifier = f'madoka4_{number:03}'
    row = lookup[identifier]
    assert not row.get('japaneseText'), 'Already confirmed: ' + identifier
    assert hashlib.sha256(Path(row['file']).read_bytes()).hexdigest() == evidence['audioHashes'][identifier]
    audio = annotations / 'madoka4-listen' / (identifier + '.mp3')
    assert audio.is_file()
    review.append({'id': identifier, 'startSeconds': row['startSeconds'], 'endSeconds': row['endSeconds'],
                   'draftText': text, 'note': note, 'userConfirmed': False, 'originalAudio': row['file'],
                   'listeningCopy': str(audio)})
document = ['# madoka4 001–021 转写初稿（待校对）', '',
            '基于本地 small/base 两个识别模型，整理近音字、标点和明显异常重复。不是人工听写确认。重点核对 002、005、008、009、017、018、021；未填入正式标注或训练清单。', '',
            '时间均对应原始 madoka4.m4a 的秒数。试听链接是原切片的 MP3 副本，不是合成语音。可直接修改同名 TXT 后发回。', '',
            '| 编号 | 原音频秒数 | 待校对日文 | 核对备注 | 原音试听 |', '| --- | --- | --- | --- | --- |']
plain = ['# madoka4 001–021 转写初稿（待校对）', '# 以下均未确认；可直接修改后发回。', '']
for row in review:
    document.append(f"| {row['id']} | {row['startSeconds']:.3f}–{row['endSeconds']:.3f} | {row['draftText']} | {row['note']} | [试听]({Path(row['listeningCopy']).as_posix()}) |")
    plain += [f"# 原音频 {row['startSeconds']:.3f}–{row['endSeconds']:.3f} 秒", row['id'] + ': ' + row['draftText'], '']
outputs = {
    annotations / 'madoka4_001-021_转写初稿.md': '\n'.join(document) + '\n',
    annotations / 'madoka4_001-021_转写待校对.txt': '\n'.join(plain) + '\n',
    annotations / 'madoka4_001-021_转写初稿.json': json.dumps({'status': 'awaiting_user_review',
        'humanListeningVerified': False, 'clips': review}, ensure_ascii=False, indent=2) + '\n',
}
for path, content in outputs.items():
    if path.exists() and path.read_text(encoding='utf-8-sig') != content:
        raise RuntimeError('Existing draft differs; preserve user edits: ' + str(path))
for path, content in outputs.items():
    path.write_text(content, encoding='utf-8-sig' if path.suffix == '.txt' else 'utf-8')
assert index_path.read_bytes() == index_bytes
print('Saved 21 review drafts with listening links. Formal labels and source audio preserved.')
