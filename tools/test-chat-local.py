"""Exercise native chat against a localhost fake AI/TTS; never read the real .env."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import hashlib
import io
import json
import subprocess
import threading
import time
import wave

project = Path(__file__).resolve().parents[1]
run = project / 'qa' / ('chat-checks-' + time.strftime('%Y%m%d-%H%M%S'))
run.mkdir(parents=True, exist_ok=False)
audit = []
buffer = io.BytesIO()
with wave.open(buffer, 'wb') as wav:
    wav.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
    wav.writeframes(bytes(9600))
audio = buffer.getvalue()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_): pass

    def response(self, body, status=200, content_type='application/json'):
        self.send_response(status)
        self.send_header('Content-Type', content_type)
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        audit.append({'method': 'GET', 'path': self.path.split('?')[0]})
        if self.path == '/openapi.json':
            self.response(json.dumps({'paths': {'/tts': {}, '/set_gpt_weights': {}, '/set_sovits_weights': {}}}).encode())
        else:
            self.response(b'{"message":"success"}')

    def do_POST(self):
        try:
            body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
            if self.path == '/tts':
                assert self.headers.get('Authorization') is None
                assert body['text_lang'] == body['prompt_lang'] == 'all_ja'
                assert body['speed_factor'] == 1 and body['prompt_text'] == '参考音声です。'
                audit.append({'method': 'POST', 'path': self.path, 'text': body['text']})
                if body['text'] == '途中までの返事です。': time.sleep(.6)
                self.response(audio, content_type='audio/wav')
                return
            assert self.path == '/v1/chat/completions'
            assert self.headers['Authorization'] == 'Bearer local-test-only'
            assert body['stream'] and body['response_format']['type'] == 'json_object'
            rinze = body['messages'][-1]['content'] == '凛世测试'
            assert ('人设：杜野凛世' if rinze else '人设：樋口円香') in body['messages'][0]['content']
            assert 'JSON' in body['messages'][0]['content']
            text = body['messages'][-1]['content']
            audit.append({'method': 'POST', 'path': self.path, 'text': text, 'messages': len(body['messages'])})
            if text == '限流测试':
                self.response(b'{"error":"test body must not be displayed"}', 429)
                return
            self.send_response(200)
            self.send_header('Content-Type', 'text/event-stream; charset=utf-8')
            self.send_header('Connection', 'close')
            self.end_headers()
            if text == '取消测试': time.sleep(1)
            output = {'sentences': [
                {'ja': '……そうですか。少しは、休んだらどうですか。', 'zh': '……这样啊。稍微休息一下怎么样。'},
                {'ja': '話くらいなら、聞きますけど。', 'zh': '只是听你说说的话，倒也可以。'}]}
            if rinze: output = {'sentences': [
                {'ja': 'プロデューサーさま……お帰りなさいませ。', 'zh': '制作人先生……欢迎回来。'},
                {'ja': '凛世は、こちらで……お待ちしておりました。', 'zh': '凛世在这里……一直等着您。'}]}
            if text == '格式测试': output = {'sentences': [{'ja': '日本語だけです。'}]}
            if text == '中途截断测试': output = {'sentences': [{'ja': '途中までの返事です。', 'zh': '这是尚未说完的回复。'}]}
            if text == '部分字幕缺失测试': output['sentences'][1].pop('zh')
            encoded = json.dumps(output, ensure_ascii=False)
            for start in range(0, len(encoded), 9):
                event = {'choices': [{'delta': {'content': encoded[start:start+9]}, 'finish_reason': None}]}
                self.wfile.write(('data: ' + json.dumps(event, ensure_ascii=False) + '\n\n').encode())
                self.wfile.flush()
                time.sleep(.012)
            event = {'choices': [{'delta': {}, 'finish_reason': 'length' if text == '中途截断测试' else 'stop'}], 'usage': {'total_tokens': 123}}
            self.wfile.write(('data: ' + json.dumps(event) + '\n\ndata: [DONE]\n\n').encode())
            self.wfile.flush()
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError): pass


server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
threading.Thread(target=server.serve_forever, daemon=True).start()
endpoint = f'http://127.0.0.1:{server.server_port}'


def fixture(name):
    folder = run / name
    folder.mkdir()
    for name, content in [('gpt.ckpt', b'fake weight, never loaded'), ('sovits.pth', b'fake weight, never loaded'),
                          ('reference.wav', audio), ('reference.txt', '参考音声です。'.encode())]:
        (folder / name).write_bytes(content)
    (folder / '.env').write_text('\n'.join([
        'DEEPSEEK_API_KEY=local-test-only', f'CHAT_API_BASE_URL={endpoint}/v1', 'CHAT_MODEL=deepseek-flash',
        'CHAT_JSON_MODE=true', 'TTS_ENABLED=true', 'TTS_AUTOSTART=false', f'TTS_BASE_URL={endpoint}',
        f'TTS_GPT_PATH={folder / "gpt.ckpt"}', f'TTS_SOVITS_PATH={folder / "sovits.pth"}',
        f'TTS_REFERENCE={folder / "reference.wav"}', f'TTS_REFERENCE_TEXT={folder / "reference.txt"}',
    ]) + '\n', encoding='utf-8')
    return folder


state = project / 'state.json'
before_state = hashlib.sha256(state.read_bytes()).hexdigest() if state.exists() else None
result = {'ok': False}
try:
    exe = project / 'MadokaPet-chat-next.exe'
    contract, ui = fixture('contract'), fixture('ui')
    for mode, folder in [('--chat-test', contract), ('--chat-smoke', ui)]:
        process = subprocess.run([str(exe), mode, str(folder)], cwd=project, timeout=60,
                                 creationflags=subprocess.CREATE_NO_WINDOW, capture_output=True)
        print(mode, 'exit', process.returncode, flush=True)
        if process.returncode:
            error = folder / ('chat-test-error.txt' if mode == '--chat-test' else 'chat-ui-smoke.json')
            print(error.read_text(encoding='utf-8-sig') if error.exists() else process.stderr.decode(errors='replace'), flush=True)
            raise RuntimeError(mode + ' failed')
    result.update(ok=True, contractRoot=str(contract), uiRoot=str(ui),
                  contract=json.loads((contract / 'chat-contract-check.json').read_text(encoding='utf-8-sig')),
                  ui=json.loads((ui / 'chat-ui-smoke.json').read_text(encoding='utf-8-sig')))
    assert (hashlib.sha256(state.read_bytes()).hexdigest() if state.exists() else None) == before_state
    result['actualPreferencesUnchanged'] = True
finally:
    server.shutdown(); server.server_close()
    (run / 'audit.json').write_text(json.dumps(audit, ensure_ascii=False, indent=2), encoding='utf-8')
    (project / 'qa/chat-checks-latest.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(result, ensure_ascii=False), flush=True)
