"""Generate all current Madoka lines using the user's local inference WebUI.

Keep original models and generated WAVs on D:, then install the external voice pack.
Does not train, alter pet preferences, or stop existing services.
"""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import shutil
import zipfile

PROJECT = Path(__file__).resolve().parents[1]


def sha(path):
    h = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(4 * 1024 * 1024), b''):
            h.update(block)
    return h.hexdigest()


def save_json(path, data):
    temporary = path.with_suffix(path.suffix + '.partial')
    temporary.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    temporary.replace(path)


def make_manifest():
    dialogues = json.loads((PROJECT / 'dialogues.madoka.json').read_text(encoding='utf-8-sig'))
    scripts = json.loads((PROJECT / 'dialogues.madoka.ja.json').read_text(encoding='utf-8-sig'))
    previous = json.loads((PROJECT / 'voices/madoka/manifest.json').read_text(encoding='utf-8-sig'))
    old = {line['displayText']: line for line in previous['lines']}
    used = {line['id'] for line in previous['lines']}
    lines = []
    for category, captions in dialogues.items():
        if category == 'note':
            continue
        texts = scripts[category]
        if len(captions) != len(texts):
            raise ValueError('Script count mismatch: ' + category)
        for caption, text in zip(captions, texts):
            if caption in old:
                line = dict(old[caption])
                line['speechText'] = text
            else:
                number = 1
                while f'{category}_{number:03}' in used:
                    number += 1
                ident = f'{category}_{number:03}'
                used.add(ident)
                line = {'id': ident, 'displayText': caption, 'speechText': text,
                        'audio': ident + '.wav', 'style': 'dry' if category == 'click' else 'calm'}
            line['category'] = category
            lines.append(line)
    expected = sum(len(captions) for category, captions in dialogues.items() if category != 'note')
    if len(lines) != expected or len({line['displayText'] for line in lines}) != expected:
        raise ValueError('Expected one voice entry for every unique current Madoka caption')
    return {'characterId': 'madoka', 'language': 'ja', 'packVersion': 'madoka1-e4-20261103',
            'note': '第4轮模型生成的非官方同人原创日语配音；中文为字幕。后续训练可替换此语音包。', 'lines': lines}


def validate_wav(path):
    import numpy as np
    import soundfile as sf
    data, rate = sf.read(path, dtype='float32', always_2d=True)
    seconds = len(data) / rate
    if not .25 <= seconds <= 25 or data.shape[1] not in (1, 2) or not np.isfinite(data).all():
        raise ValueError('Invalid generated audio: ' + str(path))
    rms = float(np.sqrt(np.mean(data * data)))
    if rms < 1e-6:
        raise ValueError('Silent generated audio: ' + str(path))
    return {'durationSeconds': seconds, 'sampleRate': rate, 'channels': data.shape[1],
            'peak': float(np.max(np.abs(data))), 'rms': rms,
            'clippedFraction': float(np.mean(np.abs(data) >= .9999)), 'sha256': sha(path)}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--root', type=Path, default=Path(r'D:\AI\MadokaVoice'))
    parser.add_argument('--generate', action='store_true')
    parser.add_argument('--install', action='store_true')
    args = parser.parse_args()
    root = args.root.resolve()
    if root.drive.upper() != 'D:':
        parser.error('Voice files must remain on D:')
    pack = root / 'output/madoka1-e4-20261103'
    pack.mkdir(parents=True, exist_ok=True)
    for key, relative in {'TEMP': 'temp', 'TMP': 'temp', 'HF_HOME': 'cache/huggingface',
                          'GRADIO_TEMP_DIR': 'temp/gradio', 'NLTK_DATA': 'cache/nltk'}.items():
        os.environ[key] = str(root / relative)
    os.environ['GRADIO_ANALYTICS_ENABLED'] = 'False'
    manifest = make_manifest()
    reference = root / 'references/ourstream-support.wav'
    reference_text = reference.with_suffix('.txt').read_text(encoding='utf-8').strip()
    models = {'gpt': root / 'GPT-SoVITS/GPT_weights_v2Pro/xxx-e4.ckpt',
              'sovits': root / 'GPT-SoVITS/SoVITS_weights_v2Pro/xxx_e4_s368.pth'}
    provenance = {'synthetic': True, 'reference': str(reference), 'referenceText': reference_text,
                  'referenceSha256': sha(reference), 'speed': 1.0, 'topK': 15, 'topP': 1.0,
                  'temperature': 1.0, 'pauseSeconds': .3, 'randomSeed': None,
                  'models': {key: {'name': path.name, 'sha256': sha(path)} for key, path in models.items()}}
    provenance_path = pack / 'generation-settings.json'
    if provenance_path.exists() and json.loads(provenance_path.read_text(encoding='utf-8')) != provenance:
        raise RuntimeError('Existing generation settings differ; choose a new pack version')
    save_json(provenance_path, provenance)
    save_json(pack / 'manifest.json', manifest)
    if args.generate:
        from gradio_client import Client, handle_file
        backups = pack / 'models'
        backups.mkdir(exist_ok=True)
        for path in models.values():
            target = backups / path.name
            if not target.exists():
                shutil.copy2(path, target)
            if sha(target) != sha(path):
                raise RuntimeError('Model snapshot mismatch')
        client = Client('http://127.0.0.1:9872', verbose=False, download_files=str(root / 'temp/voicepack-client'))
        client.predict(gpt_path='GPT_weights_v2Pro/xxx-e4.ckpt', api_name='/change_gpt_weights')
        client.predict(sovits_path='SoVITS_weights_v2Pro/xxx_e4_s368.pth', prompt_language='日文',
                       text_language='日文', api_name='/change_sovits_weights')
        for number, line in enumerate(manifest['lines'], 1):
            target = pack / line['audio']
            metadata = target.with_suffix('.generated.json')
            text_sha = hashlib.sha256(line['speechText'].encode('utf-8')).hexdigest()
            if target.exists() and metadata.exists():
                previous = json.loads(metadata.read_text(encoding='utf-8'))
                if previous.get('speechTextSha256') == text_sha and previous.get('audioSha256') == sha(target):
                    validate_wav(target)
                    print(f'{number}/{len(manifest["lines"])} existing: {line["id"]}', flush=True)
                    continue
                raise RuntimeError('Existing audio does not match metadata: ' + line['id'])
            job = client.submit(ref_wav_path=handle_file(str(reference)), prompt_text=reference_text,
                                prompt_language='日文', text=line.get('synthesisText', line['speechText']), text_language='日文',
                                how_to_cut='不切', top_k=15, top_p=1, temperature=1, ref_free=False,
                                speed=1, if_freeze=False, inp_refs=None, sample_steps=8, if_sr=False,
                                pause_second=.3, use_cuda_graph=False, use_flash_attention=False,
                                cfg_rate=0, api_name='/get_tts_wav')
            result = job.result(timeout=180)
            generated = Path(result)
            validate_wav(generated)
            temporary = target.with_suffix('.wav.partial')
            shutil.copy2(generated, temporary)
            temporary.replace(target)
            metrics = validate_wav(target)
            save_json(metadata, {'id': line['id'], 'synthetic': True, 'speechTextSha256': text_sha,
                                'audioSha256': metrics['sha256'], **metrics})
            print(f'{number}/{len(manifest["lines"])} generated: {line["id"]} ({metrics["durationSeconds"]:.2f}s)', flush=True)
    if args.install:
        installed = PROJECT / 'voices/madoka'
        report = []
        for line in manifest['lines']:
            source = pack / line['audio']
            metrics = validate_wav(source)
            metadata = source.with_suffix('.generated.json')
            generated_info = json.loads(metadata.read_text(encoding='utf-8'))
            if generated_info['audioSha256'] != sha(source) or generated_info['speechTextSha256'] != hashlib.sha256(line['speechText'].encode('utf-8')).hexdigest():
                raise ValueError('Generation provenance mismatch: ' + line['id'])
            report.append({'id': line['id'], **metrics})
        backup = pack / 'before-install'
        backup.mkdir(exist_ok=True)
        for existing in installed.iterdir():
            if existing.is_file() and existing.suffix in ('.wav', '.mp3', '.json') and not (backup / existing.name).exists():
                shutil.copy2(existing, backup / existing.name)
        for line in manifest['lines']:
            for source in (pack / line['audio'], (pack / line['audio']).with_suffix('.generated.json')):
                shutil.copy2(source, installed / source.name)
        save_json(installed / 'manifest.json', manifest)
        save_json(installed / 'generation-settings.json', provenance)
        save_json(pack / 'validation.json', {'ok': True, 'lines': len(report), 'installedDirectory': str(installed),
                                            'checkedAt': datetime.now(timezone.utc).isoformat(), 'audio': report})
        archive = pack / 'Madoka-VoicePack-e4.zip'
        with zipfile.ZipFile(archive.with_suffix('.zip.partial'), 'w', zipfile.ZIP_DEFLATED) as z:
            for file in installed.iterdir():
                if file.is_file() and file.suffix in ('.wav', '.json'):
                    z.write(file, 'voices/madoka/' + file.name)
        archive.with_suffix('.zip.partial').replace(archive)
        print(f'Installed all {len(manifest["lines"])} lines. Voice pack ZIP: {archive}', flush=True)
    print(f'Pack directory: {pack}', flush=True)


if __name__ == '__main__':
    main()
