"""Add only the four new night lines using the explicitly pinned old xxx-e4 models."""
from datetime import datetime, timezone
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil

PROJECT = Path(__file__).resolve().parents[1]
ROOT = Path(r'D:\AI\MadokaVoice')


def main():
    spec = importlib.util.spec_from_file_location('madoka_pack', Path(__file__).with_name('build-madoka-e4-pack.py'))
    helper = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helper)
    installed = PROJECT / 'voices/madoka'
    manifest_path = installed / 'manifest.json'
    before = json.loads(manifest_path.read_text(encoding='utf-8-sig'))
    manifest = helper.make_manifest()
    ids = {f'night_{n:03}' for n in range(5, 9)}
    selected = [line for line in manifest['lines'] if line['id'] in ids]
    for line in selected:
        if line['id'] == 'night_005':
            line['synthesisText'] = line['speechText'].replace('同じ行', '同じぎょう', 1)
    assert len(selected) == 4 and all(line['category'] == 'night' for line in selected)
    assert len(manifest['lines']) == 53
    old_by_id = {line['id']: line for line in before['lines']}
    assert all(line == old_by_id[line['id']] for line in manifest['lines'] if line['id'] not in ids)
    protected = {p.name: helper.sha(p) for p in installed.glob('*.wav') if p.stem not in ids}
    assert 'startup_001.wav' in protected and 'click_002.wav' in protected
    for key, relative in {'TEMP':'temp','TMP':'temp','HF_HOME':'cache/huggingface',
                          'GRADIO_TEMP_DIR':'temp/gradio','NLTK_DATA':'cache/nltk'}.items():
        os.environ[key] = str(ROOT / relative)
    os.environ['GRADIO_ANALYTICS_ENABLED'] = 'False'
    output = ROOT / 'output/madoka-night-additions-e4-20261113'
    output.mkdir(parents=True, exist_ok=True)
    backup = output / 'before-install'
    backup.mkdir(exist_ok=True)
    for name in ('manifest.json','startup_001.wav','click_002.wav'):
        if not (backup/name).exists(): shutil.copy2(installed/name, backup/name)
    helper.save_json(output/'protected-audio-hashes.json',protected)
    reference = ROOT / 'references/ourstream-support.wav'
    prompt = reference.with_suffix('.txt').read_text(encoding='utf-8').strip()
    model_paths = {'gpt':'GPT_weights_v2Pro/xxx-e4.ckpt','sovits':'SoVITS_weights_v2Pro/xxx_e4_s368.pth'}
    provenance = {'synthetic':True,'createdAt':datetime.now(timezone.utc).isoformat(),
                  'reference':str(reference),'referenceText':prompt,'referenceSha256':helper.sha(reference),
                  'speed':1.0,'topK':15,'topP':1.0,'temperature':1.0,'pauseSeconds':.3,
                  'models':{k:{'path':v,'sha256':helper.sha(ROOT/'GPT-SoVITS'/v)} for k,v in model_paths.items()}}
    helper.save_json(output/'generation-settings.json',provenance)
    from gradio_client import Client, handle_file
    client = Client('http://127.0.0.1:9872',verbose=False,download_files=str(ROOT/'temp/night-voice-client'))
    client.predict(gpt_path=model_paths['gpt'],api_name='/change_gpt_weights')
    client.predict(sovits_path=model_paths['sovits'],prompt_language='日文',text_language='日文',api_name='/change_sovits_weights')
    print('Loaded explicitly: xxx-e4.ckpt + xxx_e4_s368.pth',flush=True)
    for line in selected:
        target = output/line['audio']
        text_sha = hashlib.sha256(line['speechText'].encode('utf-8')).hexdigest()
        tts_text = line.get('synthesisText', line['speechText'])
        synthesis_sha = hashlib.sha256(tts_text.encode('utf-8')).hexdigest()
        metadata = target.with_suffix('.generated.json')
        if target.exists():
            previous = json.loads(metadata.read_text(encoding='utf-8'))
            assert previous['speechTextSha256'] == text_sha and previous['audioSha256'] == helper.sha(target)
            assert previous.get('synthesisTextSha256', previous['speechTextSha256']) == synthesis_sha
        else:
            assert not (installed/line['audio']).exists(), 'Existing user audio must not be replaced'
            job = client.submit(ref_wav_path=handle_file(str(reference)),prompt_text=prompt,prompt_language='日文',
                                text=tts_text,text_language='日文',how_to_cut='不切',top_k=15,top_p=1,
                                temperature=1,ref_free=False,speed=1,if_freeze=False,inp_refs=None,sample_steps=8,
                                if_sr=False,pause_second=.3,use_cuda_graph=False,use_flash_attention=False,cfg_rate=0,
                                api_name='/get_tts_wav')
            source = Path(job.result(timeout=180))
            helper.validate_wav(source)
            shutil.copy2(source,target)
            metrics = helper.validate_wav(target)
            helper.save_json(metadata,{'id':line['id'],'synthetic':True,'speechTextSha256':text_sha,
                                      'synthesisText':tts_text,'synthesisTextSha256':synthesis_sha,
                                      'audioSha256':metrics['sha256'],'generation':provenance,**metrics})
        metrics = helper.validate_wav(target)
        print(f"Generated {line['id']}: {metrics['durationSeconds']:.2f}s",flush=True)
    # Install only additions after the full batch passes; never copy old pack audio over user replacements.
    for name, checksum in protected.items(): assert helper.sha(installed/name) == checksum, name
    for line in selected:
        for source in (output/line['audio'],(output/line['audio']).with_suffix('.generated.json')):
            target = installed/source.name
            if target.exists(): assert helper.sha(target) == helper.sha(source), 'User file conflict: '+target.name
            else: shutil.copy2(source,target)
    helper.save_json(manifest_path,manifest)
    helper.save_json(output/'manifest.json',manifest)
    for name, checksum in protected.items(): assert helper.sha(installed/name) == checksum, name
    assert all((installed/line['audio']).is_file() for line in manifest['lines'])
    helper.save_json(output/'validation.json',{'ok':True,'addedIds':sorted(ids),'manifestEntries':len(manifest['lines']),
                                             'protectedAudioUnchanged':len(protected),'modelPaths':model_paths,
                                             'audio':[{'id':l['id'],**helper.validate_wav(installed/l['audio'])} for l in selected]})
    print('Installed four night additions; all 49 existing WAVs preserved, including both user replacements.',flush=True)


if __name__ == '__main__': main()
