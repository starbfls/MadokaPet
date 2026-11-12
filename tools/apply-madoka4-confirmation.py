"""Apply user-approved text and recover five quiet prefixes into a separate audio revision."""
import csv
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(r'D:\AI\MadokaVoice')
DIRECTORY = ROOT / 'segments/madoka1_madoka4_20261103'
ANNOTATIONS = DIRECTORY / 'annotations'
NEW_STARTS = {1: 12.8, 2: 19.5, 11: 119.0, 17: 213.4, 18: 225.85}
CHANGES = {
    1: 'え？ ああ……今日の感想ですか',
    2: '別に……強いて言うなら、\nもっと居心地のいい控室がよかったですね',
    11: 'いえ。あなたがどう思っているか聞いただけですから',
    14: '控室で泣いていたの、その子です',
    17: 'でも、そうですね\n他の子なら大喜びしてるでしょうし',
    18: 'いえ、そんなことは',
    19: '嫌ですね。すべてを評価されたいとか思っていないので',
}


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def save(path, value):
    temporary = path.with_suffix(path.suffix + '.partial')
    temporary.write_text(json.dumps(value, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    temporary.replace(path)


def clock(seconds):
    ms = round(seconds * 1000)
    return f'{ms // 60000:02}:{ms % 60000 // 1000:02}.{ms % 1000:03}'


def main():
    for key, relative in {'HF_HOME':'cache/huggingface','TORCH_HOME':'cache/torch','TEMP':'temp','TMP':'temp'}.items():
        os.environ[key] = str(ROOT / relative)
    os.environ['HF_HUB_OFFLINE'] = os.environ['TRANSFORMERS_OFFLINE'] = '1'
    import numpy as np
    import soundfile as sf
    import torch
    lib = Path(torch.__file__).parent / 'lib'
    handles = [os.add_dll_directory(str(lib))]
    os.environ['PATH'] = str(lib) + os.pathsep + os.environ.get('PATH', '')
    from faster_whisper import WhisperModel

    index_path = DIRECTORY / 'index.json'
    index = json.loads(index_path.read_text(encoding='utf-8'))
    before = json.loads(index_path.read_text(encoding='utf-8'))
    rows = [r for r in index['clips'] if r['source'] == 'madoka4.m4a']
    drafts_path = ANNOTATIONS / 'madoka4_001-021_转写初稿.json'
    drafts = json.loads(drafts_path.read_text(encoding='utf-8'))
    lookup = {r['id']: r for r in drafts['clips']}
    assert len(rows) == 21
    if any(r.get('japaneseText') for r in rows):
        raise RuntimeError('madoka4 already has labels; review existing confirmation before rerunning')
    original_hashes = {r['id']: sha(Path(r['file'])) for r in index['clips']}
    source_record = next(s for s in index['sources'] if s['file'] == 'madoka4.m4a')
    assert sha(ROOT / 'input/madoka4.m4a') == source_record['sha256']
    source = DIRECTORY / '_analysis/madoka4-source.wav'
    revised = DIRECTORY / 'madoka4_revised_20261106'
    revised.mkdir(exist_ok=True)
    batch = {'batchId': 'madoka4-user-confirmed-20261106', 'confirmedByUser': True,
             'confirmationMethod': 'user_corrected_seven_entries_and_approved_others_then_confirmed_two_typo_fixes',
             'reviewTitle': 'madoka4 001–021 用户确认原文',
             'reviewIntro': '用户修正001、002、011、014、017、018、019，其余初稿正确。002和011两处输入笔误已另行确认；019仅替换后半段。五处漏切句首已从原音频补齐并另存修订版。',
             'rawCorrections': {'001': 'え？ ああ……今日の感想ですか',
                                '002': '別に……硬硬て言うなら、\nもっと居心地のいい控室がよかったですね',
                                '011': 'いえ。あなたがどう思っているか聞いた打けですから',
                                '014': CHANGES[14], '017': CHANGES[17], '018': CHANGES[18],
                                '019后半': 'すべてを評価されたいとか思っていないので'},
             'userApprovedOthers': True, 'typoConfirmation': '是，两处都按上述修正', 'entries': []}
    changes = []
    for number, row in enumerate(rows, 1):
        text = CHANGES.get(number, lookup[row['id']]['draftText'])
        target = revised / (row['id'] + '.wav')
        old_start, old_end = row['startSeconds'], row['endSeconds']
        start = round(NEW_STARTS.get(number, old_start) * 44100) / 44100
        end = old_end
        with sf.SoundFile(source) as audio:
            assert audio.samplerate == 44100 and audio.channels == 1
            audio.seek(round(start * 44100))
            expected = audio.read(round(end * 44100) - round(start * 44100), dtype='int16')
        if not target.exists():
            if number in NEW_STARTS:
                sf.write(target, expected, 44100, subtype='PCM_16')
            else:
                shutil.copy2(Path(row['file']), target)
        actual, rate = sf.read(target, dtype='int16')
        assert rate == 44100 and np.array_equal(actual, expected), row['id']
        if number in NEW_STARTS:
            changes.append({'id': row['id'], 'oldStartSeconds': old_start, 'newStartSeconds': start,
                            'endSeconds': end, 'oldAudio': row['file'], 'newAudio': str(target),
                            'oldSha256': original_hashes[row['id']], 'newSha256': sha(target)})
        row.update(file=str(target), startSeconds=start, durationSeconds=end-start,
                   timeRange=clock(start)+'–'+clock(end),
                   asrDraft=lookup[row['id']]['draftText'], asrDraftStatus='machine_draft_awaiting_user')
        if number in NEW_STARTS:
            row['previousAudioRevision'] = changes[-1]
            row['notes'] = '；'.join(filter(None, [row.get('notes'), '已从原音频扩展句首；旧切片保留']))
        batch['entries'].append({'submittedId': row['id'], 'matchedId': row['id'], 'text': text})

    # Verify the recovered prefixes on revised audio before changing the formal index.
    model = WhisperModel('small',device='cuda',compute_type='float16',download_root=str(ROOT/'asr-models'),local_files_only=True,cpu_threads=4)
    context = json.loads((DIRECTORY/'_analysis/madoka4-prefix-review-20261106/asr-context.json').read_text(encoding='utf-8'))
    prefix_checks = []
    for number in NEW_STARTS:
        row = rows[number-1]
        segments,_ = model.transcribe(row['file'],language='ja',beam_size=5,temperature=0,
                                      condition_on_previous_text=False,vad_filter=False)
        recognized = ''.join(s.text for s in segments).strip()
        marker = {1:'ああ',2:'別に',11:'いえ',17:'でも',18:'いえ'}[number]
        found = marker in recognized
        original_context = next(r for r in context if r['id']==row['id'] and r['kind']=='context')
        context_segments = [s for s in original_context['segments'] if marker in s['text']]
        source_coverage = bool(context_segments) and row['startSeconds'] <= context_segments[0]['start'] and row['endSeconds'] >= context_segments[-1]['end']
        prefix_checks.append({'id':row['id'],'recognized':recognized,'expectedPrefix':marker,
                              'recognitionMatchesPrefix':found,'sourceContextCoversPrefix':source_coverage,
                              'sourceContextEvidence':original_context['file'],
                              'note':'最终原文以用户校对为准；切片与原始波形已逐采样核对。'})
        print(row['id']+' revised ASR: '+recognized,flush=True)
    save(ANNOTATIONS/'madoka4-revised-prefix-check.json',prefix_checks)
    if not all(r['sourceContextCoversPrefix'] for r in prefix_checks):
        raise RuntimeError('A recovered prefix needs further review; formal index has not been changed')
    del model

    backup = ANNOTATIONS/'backups/madoka4-confirmation-and-boundary-fix-20261106'
    backup.mkdir(parents=True,exist_ok=True)
    for path in [index_path,DIRECTORY/'index.csv',DIRECTORY/'日文原文填写.txt',DIRECTORY/'时间对照表.md',drafts_path,
                 ANNOTATIONS/'madoka4_001-021_转写初稿.md',ANNOTATIONS/'madoka4_001-021_转写待校对.txt']:
        if path.exists() and not (backup/path.name).exists(): shutil.copy2(path,backup/path.name)
    with (DIRECTORY/'index.csv').open(encoding='utf-8-sig',newline='') as stream:
        reader=csv.DictReader(stream); fields=reader.fieldnames; csv_rows=list(reader)
    by_id={r['id']:r for r in rows}
    for row in csv_rows:
        if row['编号'] not in by_id: continue
        clip=by_id[row['编号']]
        row.update({'开始秒':f"{clip['startSeconds']:.3f}",'结束秒':f"{clip['endSeconds']:.3f}",
                    '原音频时间段':clip['timeRange'],'时长秒':f"{clip['durationSeconds']:.3f}",
                    '备注':clip['notes'],'音频文件':clip['file']})
    with (DIRECTORY/'index.csv').open('w',encoding='utf-8-sig',newline='') as stream:
        writer=csv.DictWriter(stream,fieldnames=fields);writer.writeheader();writer.writerows(csv_rows)
    template=['# 每段时间相对于原始 m4a；madoka4 使用补齐句首后的修订音频。','']
    for row in index['clips']:
        template += [f"# {row['source']} {row['startSeconds']:.3f}–{row['endSeconds']:.3f} 秒 ({row['timeRange']})",
                     row['id']+': '+row.get('japaneseText','').replace('\n','\n    '),'']
    (DIRECTORY/'日文原文填写.txt').write_text('\n'.join(template)+'\n',encoding='utf-8-sig')
    save(index_path,index)
    batch_path=ANNOTATIONS/'madoka4-confirmation-batch-20261106.json'
    save(batch_path,batch)
    subprocess.run([sys.executable,str(Path(__file__).with_name('import-user-transcripts.py')),
                    '--directory',str(DIRECTORY),'--batch',str(batch_path)],check=True)
    current=json.loads(index_path.read_text(encoding='utf-8'))
    final={r['id']:r for r in current['clips']}
    listen=ANNOTATIONS/'madoka4-revised-listen'
    listen.mkdir(exist_ok=True)
    document=['# madoka4 已确认原文（21段）','','用户已确认以下台词；001、002、011、017、018的句首已补齐，音频另存在 madoka4_revised_20261106，旧版切片保留。字幕用字、换行依用户修正；002和011输入笔误已另行确认。','',
              '| 编号 | 原音频秒数 | 确认原文 | 修订原音试听 |','| --- | --- | --- | --- |']
    for entry in batch['entries']:
        row=final[entry['matchedId']]
        audio=listen/(row['id']+'.mp3')
        if not audio.exists():
            subprocess.run([str(ROOT/'GPT-SoVITS/ffmpeg.exe'),'-hide_banner','-loglevel','error','-nostdin',
                            '-i',row['file'],'-c:a','libmp3lame','-b:a','128k',str(audio)],check=True)
        text=row['japaneseText'].replace('\n','<br>')
        document.append(f"| {row['id']} | {row['startSeconds']:.3f}–{row['endSeconds']:.3f} | {text} | [试听]({audio.as_posix()}) |")
    (ANNOTATIONS/'madoka4_确认原文.md').write_text('\n'.join(document)+'\n',encoding='utf-8')
    drafts.update(status='resolved_by_user',userConfirmed=True)
    for row in drafts['clips']:
        row.update(userConfirmed=True,confirmedText=final[row['id']]['japaneseText'],
                   confirmationBatch=batch['batchId'],currentAudio=final[row['id']]['file'])
    save(drafts_path,drafts)
    notice='已完成用户校对及五处句首补齐；此文件保留旧初稿。请以 madoka4_确认原文.md 和 index.json 为准。'
    for path in (ANNOTATIONS/'madoka4_001-021_转写初稿.md',ANNOTATIONS/'madoka4_001-021_转写待校对.txt'):
        text=path.read_text(encoding='utf-8-sig')
        if notice not in text: path.write_text(notice+'\n\n'+text,encoding='utf-8')
    timeline=['# 音频切分时间对照表','','时间相对于各自原始 m4a。madoka4 的修订切片保留原速、音量、单声道44.1kHz PCM16；原 m4a 和旧切片均保留。','']
    for source_record in current['sources']:
        timeline += ['## '+source_record['file'],'','| 编号 | 开始秒 | 结束秒 | 时间段 | 时长 | 备注 |','| --- | ---: | ---: | --- | ---: | --- |']
        for row in current['clips']:
            if row['source']!=source_record['file']: continue
            timeline.append(f"| [{row['id']}]({Path(row['file']).as_posix()}) | {row['startSeconds']:.3f} | {row['endSeconds']:.3f} | {row['timeRange']} | {row['durationSeconds']:.3f}s | {row['notes']} |")
        timeline.append('')
    (DIRECTORY/'时间对照表.md').write_text('\n'.join(timeline)+'\n',encoding='utf-8')
    for row in before['clips']:
        assert sha(Path(row['file']))==original_hashes[row['id']]
        if row['source']=='madoka1.m4a': assert row==final[row['id']]
    save(ANNOTATIONS/'madoka4-boundary-revision-20261106.json',{'ok':True,'originalAudioPreserved':True,
          'newDirectory':str(revised),'changedBoundaries':changes,'prefixChecks':prefix_checks,
          'transcriptCounts':current['transcriptCounts'],'trainingStarted':False})
    print(json.dumps({'ok':True,'confirmedMadoka4Clips':21,'recoveredPrefixes':len(changes),
                      'transcriptCounts':current['transcriptCounts'],'trainingStarted':False},ensure_ascii=False),flush=True)


if __name__=='__main__': main()
