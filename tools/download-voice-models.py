"""Download only the official V2Pro inference files, with size and LFS SHA-256 checks."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import time
import urllib.parse
import urllib.request


def api(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        return json.load(response)


def digest(path):
    checksum = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(4 * 1024 * 1024), b""):
            checksum.update(block)
    return checksum.hexdigest()


def download(url, target, size, sha=None):
    target.parent.mkdir(parents=True, exist_ok=True)
    if target.exists() and target.stat().st_size == size and (not sha or digest(target) == sha):
        print(f"Verified existing: {target.name}", flush=True)
        return
    partial = target.with_suffix(target.suffix + ".partial")
    for attempt in range(3):
        offset = partial.stat().st_size if partial.exists() else 0
        try:
            if offset < size:
                request = urllib.request.Request(url, headers={"Range": f"bytes={offset}-"} if offset else {})
                with urllib.request.urlopen(request, timeout=120) as response:
                    append = offset > 0 and response.status == 206
                    with partial.open("ab" if append else "wb") as destination:
                        shutil.copyfileobj(response, destination, 1024 * 1024)
            if partial.stat().st_size != size or (sha and digest(partial) != sha):
                # This task-owned partial is never reused after an integrity failure.
                partial.unlink(missing_ok=True)
                raise ValueError("Size or SHA-256 mismatch: " + target.name)
            partial.replace(target)
            print(f"Downloaded and verified: {target.name} ({size / 1048576:.1f} MiB)", flush=True)
            return
        except Exception:
            if attempt == 2:
                raise
            time.sleep(2)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", type=Path, default=Path(r"D:\AI\MadokaVoice"))
    args = parser.parse_args()
    root = args.root.resolve()
    if root.drive.upper() != "D:":
        parser.error("Install location must be on D:")
    repository = root / "GPT-SoVITS"
    revision = api("https://huggingface.co/api/models/lj1995/GPT-SoVITS")["sha"]
    tree = api(f"https://huggingface.co/api/models/lj1995/GPT-SoVITS/tree/{revision}?recursive=true")
    files = {entry["path"]: entry for entry in tree if entry["type"] == "file"}
    selected = [name for name in files if name.startswith(("chinese-roberta-wwm-ext-large/", "chinese-hubert-base/"))]
    selected += ["s1v3.ckpt", "v2Pro/s2Gv2Pro.pth", "sv/pretrained_eres2netv2w24s4ep4.ckpt"]
    total = sum(files[name]["size"] for name in selected)
    if shutil.disk_usage(root).free < total + 2 * 1024**3:
        raise RuntimeError("Not enough D: space for models plus 2 GiB working room")
    report = []
    for name in selected:
        entry = files[name]
        sha = entry.get("lfs", {}).get("oid")
        target = repository / "GPT_SoVITS" / "pretrained_models" / name
        url = f"https://huggingface.co/lj1995/GPT-SoVITS/resolve/{revision}/{urllib.parse.quote(name)}"
        download(url, target, entry["size"], sha)
        report.append({"path": name, "bytes": entry["size"], "sha256": digest(target)})
    ff_tree = api("https://huggingface.co/api/models/lj1995/VoiceConversionWebUI/tree/main")
    for name in ("ffmpeg.exe", "ffprobe.exe"):
        entry = next(entry for entry in ff_tree if entry["path"] == name)
        download(f"https://huggingface.co/lj1995/VoiceConversionWebUI/resolve/main/{name}", repository / name, entry["size"], entry.get("lfs", {}).get("oid"))
        runtime = repository / "runtime"
        runtime.mkdir(exist_ok=True)
        if not (runtime / name).exists():
            os.link(repository / name, runtime / name)
    language_model = repository / "GPT_SoVITS" / "pretrained_models" / "fast_langdetect" / "lid.176.bin"
    language_model.parent.mkdir(exist_ok=True)
    expected_md5 = "01810bc59c6a3d2b79c79e6336612f65"
    def valid_language_model():
        if not language_model.exists():
            return False
        checksum = hashlib.md5()
        with language_model.open("rb") as source:
            for block in iter(lambda: source.read(4 * 1024 * 1024), b""):
                checksum.update(block)
        return checksum.hexdigest() == expected_md5
    if not valid_language_model():
        partial = language_model.with_suffix(".bin.partial")
        with urllib.request.urlopen("https://dl.fbaipublicfiles.com/fasttext/supervised-models/lid.176.bin", timeout=120) as source, partial.open("wb") as destination:
            shutil.copyfileobj(source, destination, 1024 * 1024)
        partial.replace(language_model)
        if not valid_language_model():
            raise ValueError("Language model checksum mismatch")
    print("Verified FastText language segmentation model", flush=True)
    configuration = {"custom": {"device": "cuda", "is_half": True, "version": "v2Pro",
        "t2s_weights_path": "GPT_SoVITS/pretrained_models/s1v3.ckpt",
        "vits_weights_path": "GPT_SoVITS/pretrained_models/v2Pro/s2Gv2Pro.pth",
        "bert_base_path": "GPT_SoVITS/pretrained_models/chinese-roberta-wwm-ext-large",
        "cnhuhbert_base_path": "GPT_SoVITS/pretrained_models/chinese-hubert-base"}}
    # JSON is valid YAML, accepted by GPT-SoVITS; keep upstream's default config intact.
    (root / "tts-madoka.yaml").write_text(json.dumps(configuration, indent=2), encoding="utf-8")
    (root / "models-installed.json").write_text(json.dumps({"repository": "lj1995/GPT-SoVITS", "revision": revision, "files": report}, indent=2), encoding="utf-8")
    print("V2Pro inference files ready. No character voice has been trained or generated.", flush=True)


if __name__ == "__main__":
    main()
