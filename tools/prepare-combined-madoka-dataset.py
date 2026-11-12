"""Prepare the 44 reviewed clips for a new experiment without running extraction or training."""
import hashlib
import json
from pathlib import Path
import sys
import wave

root = Path(r'D:\AI\MadokaVoice')
source = root / 'segments/madoka1_madoka4_20261103'
index = json.loads((source / 'index.json').read_text(encoding='utf-8'))
rows = index['clips']
assert len(rows) == 44 and all(r.get('japaneseText') for r in rows)
assert all(r.get('transcriptConfirmedByUser') for r in rows if r['source'] == 'madoka4.m4a')
pilot = json.loads((root / 'training/madoka1_pilot_v1/dataset.json').read_text(encoding='utf-8'))
assert pilot['pronunciationConfirmedByUser']['283'] == 'ツバサ'
sys.path.insert(0, str(root / 'GPT-SoVITS/GPT_SoVITS'))
from text.cleaner import clean_text

lines, items = [], []
for row in rows:
    audio = Path(row['file'])
    original = row['japaneseText']
    assert audio.with_suffix('.txt').read_text(encoding='utf-8').strip() == original.strip()
    text = ''.join(original.splitlines()).strip()
    if row['id'] == 'madoka1_002': text = text.replace('283プロダクション','ツバサプロダクション',1)
    assert not any(c in text for c in '|\n\r')
    with wave.open(str(audio),'rb') as wav:
        assert wav.getnchannels()==1 and wav.getsampwidth()==2 and wav.getframerate()==44100
        seconds=wav.getnframes()/wav.getframerate()
        assert abs(seconds-row['durationSeconds'])<.001
    phones,_,_=clean_text(text,'ja','v2Pro')
    assert phones, row['id']
    lines.append(f'{audio.as_posix()}|madoka|ja|{text}')
    items.append({'id':row['id'],'audio':str(audio),'sha256':hashlib.sha256(audio.read_bytes()).hexdigest(),
                  'durationSeconds':seconds,'originalText':original,'trainingText':text})
destination=root/'training/madoka1_4_v1'
destination.mkdir(parents=True,exist_ok=True)
content='\n'.join(lines)+'\n'
label=destination/'madoka1_4.list'
if label.exists() and label.read_text(encoding='utf-8') != content:
    raise RuntimeError('Existing combined list differs; preserve user changes')
label.write_text(content,encoding='utf-8')
report={'experiment':'madoka1_4_v1','version':'v2Pro','clips':len(items),
        'audioSeconds':sum(r['durationSeconds'] for r in items),'items':items,
        'audioDirectorySetting':'Leave blank: list entries contain absolute paths in two directories.',
        'featuresExtracted':False,'trainingStarted':False}
(destination/'dataset.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
print(json.dumps({k:v for k,v in report.items() if k!='items'},ensure_ascii=False),flush=True)
print(str(label),flush=True)
