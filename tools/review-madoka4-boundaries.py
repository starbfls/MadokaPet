"""Inspect original source context around user-reported missing quiet prefixes."""
import gc
import hashlib
import json
import os
from pathlib import Path

root = Path(r'D:\AI\MadokaVoice')
directory = root / 'segments/madoka1_madoka4_20261103'
for key, relative in {'HF_HOME':'cache/huggingface','TORCH_HOME':'cache/torch','TEMP':'temp','TMP':'temp'}.items():
    os.environ[key] = str(root / relative)
os.environ['HF_HUB_OFFLINE'] = os.environ['TRANSFORMERS_OFFLINE'] = '1'
import torch
import soundfile as sf
lib = Path(torch.__file__).parent / 'lib'
handles = [os.add_dll_directory(str(lib))]
os.environ['PATH'] = str(lib) + os.pathsep + os.environ.get('PATH','')
from faster_whisper import WhisperModel

index = json.loads((directory / 'index.json').read_text(encoding='utf-8'))
rows = [r for r in index['clips'] if r['source'] == 'madoka4.m4a']
source = directory / '_analysis/madoka4-source.wav'
work = directory / '_analysis/madoka4-prefix-review-20261106'
work.mkdir(exist_ok=True)
model = WhisperModel('small',device='cuda',compute_type='float16',download_root=str(root/'asr-models'),local_files_only=True,cpu_threads=4)
result = []
for n in (1,2,11,17,18):
    row = rows[n-1]
    previous_end = rows[n-2]['endSeconds'] if n > 1 else 0
    begin = max(previous_end + .15, row['startSeconds'] - 6)
    end = row['endSeconds'] + .1
    for kind, a, b in (('context',begin,end),('prefix',begin,row['startSeconds']+.12)):
        file = work / (row['id']+'-'+kind+'.wav')
        with sf.SoundFile(source) as audio:
            rate = audio.samplerate
            a_frame,b_frame = round(a*rate),round(b*rate)
            audio.seek(a_frame)
            data = audio.read(b_frame-a_frame,dtype='int16')
        if not file.exists(): sf.write(file,data,rate,subtype='PCM_16')
        segments,_=model.transcribe(str(file),language='ja',beam_size=5,temperature=0,
                                   condition_on_previous_text=False,vad_filter=False,word_timestamps=True)
        parts=[{'start':s.start+a_frame/rate,'end':s.end+a_frame/rate,'text':s.text,
                'avgLogprob':s.avg_logprob,'noSpeechProb':s.no_speech_prob,
                'words':[{'start':w.start+a_frame/rate,'end':w.end+a_frame/rate,'text':w.word,'probability':w.probability} for w in s.words or []]}
               for s in segments]
        item={'id':row['id'],'kind':kind,'start':a_frame/rate,'end':b_frame/rate,'file':str(file),'segments':parts}
        result.append(item)
        (work/'asr-context.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
        print(json.dumps(item,ensure_ascii=False),flush=True)
print('Context-only review complete. Formal labels and existing clips unchanged.',flush=True)
