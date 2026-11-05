"""Contract tests against a local fake TTS service, without cloning a voice."""
import importlib.util
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import urllib.parse
import wave
from http.server import BaseHTTPRequestHandler, HTTPServer

base = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("generator", base / "generate-voice-pack.py")
generator = importlib.util.module_from_spec(spec)
spec.loader.exec_module(generator)
buffer = io.BytesIO()
with wave.open(buffer, "wb") as audio:
    audio.setparams((1, 2, 16000, 0, "NONE", "not compressed"))
    audio.writeframes(bytes(8000))
data = buffer.getvalue()
assert abs(generator.validate_audio(data) - .25) < .001
try:
    generator.validate_audio(b"not audio")
except (wave.Error, EOFError):
    pass
else:
    raise AssertionError("Invalid audio accepted")
requests = []


class Service(BaseHTTPRequestHandler):
    def do_GET(self):
        url = urllib.parse.urlsplit(self.path)
        requests.append((url.path, dict(urllib.parse.parse_qsl(url.query))))
        self.send_response(200)
        self.end_headers()
        self.wfile.write(b'"success"')

    def do_POST(self):
        payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        requests.append((self.path, payload))
        self.send_response(200)
        self.send_header("Content-Type", "audio/wav")
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *_):
        pass


server = HTTPServer(("127.0.0.1", 0), Service)
worker = threading.Thread(target=server.serve_forever, daemon=True)
worker.start()
try:
    with tempfile.TemporaryDirectory(prefix="voice-contract-", dir=base.parent / "qa") as folder:
        root = Path(folder)
        reference = root / "reference.wav"
        reference.write_bytes(data)
        transcript = root / "reference.txt"
        transcript.write_text("参考音声の文字起こし。", encoding="utf-8")
        manifest = root / "manifest.json"
        manifest.write_text(json.dumps({"lines": [{"id": "test", "displayText": "测试字幕", "speechText": "テストです。", "audio": "test.wav"}]}), encoding="utf-8")
        command = [sys.executable, str(base / "generate-voice-pack.py"), "--manifest", str(manifest),
                   "--reference", str(reference), "--reference-text", str(transcript),
                   "--service", f"http://127.0.0.1:{server.server_port}"]
        subprocess.run(command + ["--dry-run"], check=True, stdout=subprocess.PIPE)
        assert not requests and not (root / "test.wav").exists()
        weights = root / "test weights.ckpt"
        weights.write_bytes(b"test only; not a model")
        subprocess.run(command + ["--gpt", str(weights), "--sovits", str(weights)], check=True, stdout=subprocess.PIPE)
        assert len(requests) == 3 and requests[2][0] == "/tts"
        assert requests[0] == ("/set_gpt_weights", {"weights_path": str(weights)})
        assert requests[1] == ("/set_sovits_weights", {"weights_path": str(weights)})
        payload = requests[2][1]
        assert payload["text"] == "テストです。" and payload["text_lang"] == payload["prompt_lang"] == "all_ja"
        assert payload["prompt_text"] == transcript.read_text(encoding="utf-8") and not payload["streaming_mode"]
        assert (root / "test.wav").read_bytes() == data
        assert json.loads((root / "test.generated.json").read_text(encoding="utf-8"))["synthetic"]
        subprocess.run(command, check=True, stdout=subprocess.PIPE)
        assert len(requests) == 3
        result = subprocess.run(command + ["--id", "unknown"], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        assert result.returncode != 0 and len(requests) == 3
finally:
    server.shutdown()
    server.server_close()
print("PASS: WAV validation, Japanese TTS POST, model-switch GET, exact reference transcript, dry-run, output, metadata, skip-existing and unknown-ID checks")
