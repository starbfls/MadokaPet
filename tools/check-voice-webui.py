"""Start the real training UI without a browser, test read-only endpoints, then stop it."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import urllib.request
import urllib.error

parser=argparse.ArgumentParser()
parser.add_argument("--root",type=Path,default=Path(r"D:\AI\MadokaVoice"))
args=parser.parse_args()
root=args.root.resolve()
for key,relative in {"HF_HOME":"cache/huggingface","TORCH_HOME":"cache/torch","MODELSCOPE_CACHE":"cache/modelscope","TEMP":"temp","TMP":"temp","NLTK_DATA":"cache/nltk"}.items():
    os.environ[key]=str(root/relative)
os.environ.update({"PYTHONUTF8":"1","PYTHONNOUSERSITE":"1","is_share":"False","GRADIO_ANALYTICS_ENABLED":"False","HF_HUB_DISABLE_TELEMETRY":"1","GSV_SKIP_G2PW_DOWNLOAD":"1"})
logs=root/"logs"
logs.mkdir(exist_ok=True)
from importlib.metadata import version
report={"ok":False,"gradio":version("gradio"),"gradioClient":version("gradio-client"),"trainingStarted":False}
def get(path):
    try:
        with urllib.request.urlopen("http://127.0.0.1:9874"+path,timeout=10) as response:
            data=response.read()
            return response.status,data
    except urllib.error.HTTPError as error:
        body=error.read().decode("utf-8",errors="replace")
        raise RuntimeError(f"{path}: HTTP {error.code}: {body[:1800]}") from error
try:
    get("/config")
except OSError:
    pass
else:
    raise RuntimeError("Port 9874 is already occupied; will not stop the existing service")
bootstrap="import sys,webbrowser,runpy; webbrowser.open=lambda *a,**k: True; webbrowser.open_new_tab=lambda *a,**k: True; sys.argv=['webui.py','zh_CN']; runpy.run_path('webui.py',run_name='__main__')"
with (logs/"webui-startup-check.log").open("w",encoding="utf-8") as output:
    worker=subprocess.Popen([sys.executable,"-u","-c",bootstrap],cwd=root/"GPT-SoVITS",stdout=output,stderr=subprocess.STDOUT,creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        deadline=time.monotonic()+150
        config=None
        while time.monotonic()<deadline and worker.poll() is None:
            try:
                _,body=get("/config"); config=json.loads(body);break
            except OSError:
                time.sleep(1)
        if config is not None:
            root_status,_=get("/")
            info_status,info_body=get("/info")
            info=json.loads(info_body)
            report.update({"rootHttpStatus":root_status,"configVersion":config.get("version"),"components":len(config.get("components",[])),
                "infoHttpStatus":info_status,"namedEndpoints":len(info.get("named_endpoints",{}))})
            report["ok"]=root_status==200 and info_status==200 and report["components"]>50
        else:
            report["error"]="UI failed before /config became available"
    except Exception as error:
        report["error"]=str(error)
        time.sleep(2)  # Let the server finish logging the failing request.
    finally:
        if worker.poll() is None:
            worker.terminate()
            try:
                worker.wait(timeout=10)
            except subprocess.TimeoutExpired:
                worker.kill();worker.wait()
(root/"webui-check.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")
print(json.dumps(report,ensure_ascii=False),flush=True)
if not report["ok"]:
    print((logs/"webui-startup-check.log").read_text(encoding="utf-8",errors="replace")[-6500:])
    raise SystemExit(1)
