"""Prepare the Japanese UI launcher and local upstream compatibility patches."""
import argparse
from pathlib import Path
import shutil

parser=argparse.ArgumentParser()
parser.add_argument("--root",type=Path,default=Path(r"D:\AI\MadokaVoice"))
args=parser.parse_args()
root=args.root.resolve()
if root.drive.upper()!="D:":
    parser.error("Voice environment must stay on D:")
source=root/"GPT-SoVITS/webui.py"
text=source.read_text(encoding="utf-8")
if 'GSV_SKIP_G2PW_DOWNLOAD' not in text:
    needle='if os.path.exists("GPT_SoVITS/text/G2PWModel"):'
    if text.count(needle)!=1:
        raise RuntimeError("Unknown upstream G2PW startup block; not patching")
    backup=root/"logs/webui-before-japanese-startup.py"
    if not backup.exists():
        shutil.copy2(source,backup)
    text=text.replace(needle,'if os.environ.get("GSV_SKIP_G2PW_DOWNLOAD", "0") == "1":\n    print("Japanese-only startup: optional Chinese G2PW download skipped.")\nelif os.path.exists("GPT_SoVITS/text/G2PWModel"):',1)
    compile(text,str(source),"exec")
    source.write_text(text,encoding="utf-8")
old_name_cleanup='exp_name = exp_name.rstrip(" ")'
new_name_cleanup='exp_name = exp_name.strip()'
if text.count(old_name_cleanup)+text.count(new_name_cleanup)!=6:
    raise RuntimeError("Unknown experiment-name handling; not patching")
if old_name_cleanup in text:
    backup=root/"logs/webui-before-experiment-whitespace-fix.py"
    if not backup.exists():
        shutil.copy2(source,backup)
    text=text.replace(old_name_cleanup,new_name_cleanup)
    compile(text,str(source),"exec")
    source.write_text(text,encoding="utf-8")
shutil.copy2(Path(__file__).with_name("Start-Training-WebUI.ps1"),root/"Start-Training-WebUI.ps1")
(root/"Start-Training-WebUI.cmd").write_text('@echo off\npowershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-Training-WebUI.ps1"\n',encoding="ascii")
print("Japanese UI launcher ready. Chinese G2PW is explicitly skipped, not marked as installed.")
print("Experiment names trim leading/trailing whitespace in all six formatting/training callbacks.")
