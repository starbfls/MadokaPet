"""Prepare human-approved Madoka labels and the matching official training weight.

Does not extract features or start training. Original audio/transcripts stay intact.
"""
import argparse
import importlib.util
import json
from pathlib import Path
import shutil
import urllib.parse
import wave

spec = importlib.util.spec_from_file_location("voice_download", Path(__file__).with_name("download-voice-models.py"))
downloader = importlib.util.module_from_spec(spec)
spec.loader.exec_module(downloader)


def write_checked(path, content):
    """Keep repeat runs safe; never replace manually edited pilot labels."""
    if path.exists():
        if path.read_text(encoding="utf-8") != content:
            raise RuntimeError(f"Existing file differs; review before replacing: {path}")
    else:
        path.write_text(content, encoding="utf-8")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", type=Path, default=Path(r"D:\AI\MadokaVoice"))
    parser.add_argument("--tsubasa-confirmed", action="store_true", required=True)
    parser.add_argument("--download-training-weight", action="store_true")
    args = parser.parse_args()
    root = args.root.resolve()
    if root.drive.upper() != "D:":
        parser.error("Voice files must stay on D:")
    source = root / "segments/madoka1_madoka4_20261103"
    index = json.loads((source / "index.json").read_text(encoding="utf-8"))
    clips = sorted((c for c in index["clips"] if c["source"] == "madoka1.m4a"), key=lambda c: c["id"])
    if len(clips) != 23:
        raise RuntimeError("Expected exactly 23 reviewed madoka1 clips")
    lines, manifest = [], []
    for number, clip in enumerate(clips, 1):
        if clip["id"] != f"madoka1_{number:03}":
            raise RuntimeError("Clip numbering mismatch")
        original = clip.get("japaneseText", "")
        audio = Path(clip["file"])
        if not original.strip() or not audio.is_file():
            raise RuntimeError(f"Missing reviewed text/audio: {clip['id']}")
        sidecar = audio.with_suffix(".txt").read_text(encoding="utf-8").strip()
        if sidecar != original.strip():
            raise RuntimeError(f"Original text/sidecar mismatch: {clip['id']}")
        text = "".join(original.splitlines()).strip()
        if clip["id"] == "madoka1_002":
            if not text.startswith("283プロダクション"):
                raise RuntimeError("Unexpected text in pronunciation override")
            text = text.replace("283プロダクション", "ツバサプロダクション", 1)
        if any(c in text for c in "|\r\n"):
            raise RuntimeError("Invalid label delimiter")
        with wave.open(str(audio), "rb") as wav:
            duration = wav.getnframes() / wav.getframerate()
            if wav.getnchannels() != 1 or wav.getsampwidth() != 2 or abs(duration - clip["durationSeconds"]) > 0.01:
                raise RuntimeError(f"Unexpected audio format/duration: {audio}")
        lines.append(f"{audio.as_posix()}|madoka|ja|{text}")
        manifest.append({"id": clip["id"], "audio": str(audio), "durationSeconds": duration,
                         "sha256": downloader.digest(audio), "originalText": original, "trainingText": text})
    destination = root / "training/madoka1_pilot_v1"
    destination.mkdir(parents=True, exist_ok=True)
    label = destination / "madoka1.list"
    write_checked(label, "\n".join(lines) + "\n")
    details = {"experiment": "madoka1_pilot_v1", "version": "v2Pro", "clips": len(clips),
               "audioSeconds": sum(c["durationSeconds"] for c in manifest),
               "pronunciationConfirmedByUser": {"283": "ツバサ"}, "items": manifest}
    write_checked(destination / "dataset.json", json.dumps(details, ensure_ascii=False, indent=2) + "\n")
    if args.download_training_weight:
        report_path = root / "models-installed.json"
        report = json.loads(report_path.read_text(encoding="utf-8"))
        revision = report["revision"]
        name = "v2Pro/s2Dv2Pro.pth"
        entries = downloader.api(f"https://huggingface.co/api/models/lj1995/GPT-SoVITS/tree/{revision}/v2Pro")
        entry = next(e for e in entries if e["path"] == name)
        expected_sha = entry["lfs"]["oid"]
        target = root / "GPT-SoVITS/GPT_SoVITS/pretrained_models" / name
        if shutil.disk_usage(root).free < entry["size"] + 2 * 1024**3:
            raise RuntimeError("Need model size plus 2 GiB working space")
        downloader.download(f"https://huggingface.co/lj1995/GPT-SoVITS/resolve/{revision}/{urllib.parse.quote(name)}",
                            target, entry["size"], expected_sha)
        record = {"path": name, "bytes": entry["size"], "sha256": downloader.digest(target)}
        existing = next((f for f in report["files"] if f["path"] == name), None)
        if existing and existing != record:
            raise RuntimeError("Training model record conflict")
        if existing is None:
            backup = root / "logs/models-installed-before-training-weight.json"
            if not backup.exists():
                shutil.copy2(report_path, backup)
            report["files"].append(record)
            report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    weight = root / "GPT-SoVITS/GPT_SoVITS/pretrained_models/v2Pro/s2Dv2Pro.pth"
    print(json.dumps({"label": str(label), "audioDirectory": str(source / "madoka1"),
                      "clips": len(clips), "audioSeconds": details["audioSeconds"],
                      "trainingDiscriminatorPresent": weight.is_file(),
                      "featuresExtracted": False, "trainingStarted": False}, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    main()
