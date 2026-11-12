"""Offline ASR drafts for the existing 21 madoka4 cuts; never confirmed labels."""
import argparse
import gc
import hashlib
import json
import os
from pathlib import Path
import subprocess


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def save(path, data):
    temporary = path.with_suffix(path.suffix + '.partial')
    temporary.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    temporary.replace(path)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--root', type=Path, default=Path(r'D:\AI\MadokaVoice'))
    args = parser.parse_args()
    root = args.root.resolve()
    if root.drive.upper() != 'D:':
        parser.error('Voice workspace must remain on D:')
    directory = root / 'segments/madoka1_madoka4_20261103'
    annotations = directory / 'annotations'
    index_path = directory / 'index.json'
    index_hash = digest(index_path)
    index = json.loads(index_path.read_text(encoding='utf-8'))
    rows = sorted((r for r in index['clips'] if r['source'] == 'madoka4.m4a'), key=lambda r: r['id'])
    if len(rows) != 21:
        raise RuntimeError('Expected 21 existing madoka4 clips')
    hashes = {r['id']: digest(Path(r['file'])) for r in rows}
    for key, relative in {'HF_HOME': 'cache/huggingface', 'TORCH_HOME': 'cache/torch',
                          'TEMP': 'temp', 'TMP': 'temp'}.items():
        os.environ[key] = str(root / relative)
    os.environ['HF_HUB_OFFLINE'] = os.environ['TRANSFORMERS_OFFLINE'] = '1'
    import torch
    dll = Path(torch.__file__).parent / 'lib'
    handles = [os.add_dll_directory(str(dll))]
    os.environ['PATH'] = str(dll) + os.pathsep + os.environ.get('PATH', '')
    from faster_whisper import WhisperModel
    cache = annotations / 'madoka4_001-021-asr-raw.json'
    evidence = json.loads(cache.read_text(encoding='utf-8')) if cache.exists() else {
        'audioHashes': hashes, 'models': {}, 'userConfirmed': False, 'humanListeningVerified': False}
    if evidence['audioHashes'] != hashes:
        raise RuntimeError('Existing ASR cache refers to different audio')
    device = 'cuda' if torch.cuda.is_available() else 'cpu'
    for name in ('small', 'base'):
        results = evidence['models'].setdefault(name, {})
        if len(results) == len(rows):
            continue
        model = WhisperModel(name, device=device, compute_type='float16' if device == 'cuda' else 'int8',
                             download_root=str(root / 'asr-models'), local_files_only=True, cpu_threads=4)
        for row in rows:
            if row['id'] in results:
                continue
            segments, _ = model.transcribe(row['file'], language='ja', beam_size=5, temperature=0,
                                           condition_on_previous_text=False, vad_filter=False,
                                           word_timestamps=True, initial_prompt='日本語の会話。')
            parts = [{'start': s.start, 'end': s.end, 'text': s.text, 'avgLogprob': s.avg_logprob,
                      'noSpeechProb': s.no_speech_prob,
                      'words': [{'start': w.start, 'end': w.end, 'text': w.word, 'probability': w.probability}
                                for w in s.words or []]} for s in segments]
            results[row['id']] = {'text': ''.join(s['text'] for s in parts).strip(), 'segments': parts}
            save(cache, evidence)
            print(f"{row['id']} [{name}] {results[row['id']]['text']}", flush=True)
        del model
        gc.collect()
        if device == 'cuda':
            torch.cuda.empty_cache()
    listen = annotations / 'madoka4-listen'
    listen.mkdir(exist_ok=True)
    for row in rows:
        target = listen / (row['id'] + '.mp3')
        if not target.exists():
            subprocess.run([str(root / 'GPT-SoVITS/ffmpeg.exe'), '-hide_banner', '-loglevel', 'error',
                            '-nostdin', '-i', row['file'], '-c:a', 'libmp3lame', '-b:a', '128k', str(target)], check=True)
    assert digest(index_path) == index_hash, 'Formal index unexpectedly changed'
    assert all(digest(Path(r['file'])) == hashes[r['id']] for r in rows), 'Original audio changed'
    document = ['# madoka4 001–021 自动转写对照（待校对）', '',
                '两个本地日语识别模型的原始候选，不代表人工听写确认。音频链接为原切片的 MP3 副本。正式日文标注、音频和训练清单未修改。', '',
                '| 编号 | 原文件时间（秒） | small 候选 | base 候选 | 原音 |', '| --- | --- | --- | --- | --- |']
    for row in rows:
        a = evidence['models']['small'][row['id']]['text'].replace('|', '｜')
        b = evidence['models']['base'][row['id']]['text'].replace('|', '｜')
        audio = (listen / (row['id'] + '.mp3')).as_posix()
        document.append(f"| {row['id']} | {row['startSeconds']:.3f}–{row['endSeconds']:.3f} | {a} | {b} | [试听]({audio}) |")
    (annotations / 'madoka4_001-021_自动转写对照.md').write_text('\n'.join(document) + '\n', encoding='utf-8')
    print('All 21 clips transcribed by both models; original cuts and formal labels unchanged.', flush=True)


if __name__ == '__main__':
    main()
