"""Encode the app's already-rendered preview frames; no character art is drawn or edited here."""
import json
import sys
from pathlib import Path
from PIL import Image

root = Path(sys.argv[1]).resolve()
character = sys.argv[2] if len(sys.argv) > 2 else 'madoka'
if character not in {'madoka', 'rinze'}:
    raise SystemExit('Unknown character')
paths = sorted((root / (character + "-idle-frames")).glob("frame-*.png"))
timing_file = 'idle-preview-timing.json' if character == 'madoka' else character + '-idle-preview-timing.json'
timing = json.loads((root / timing_file).read_text(encoding="utf-8-sig"))
if len(paths) != timing["frames"]:
    raise SystemExit("Missing rendered preview frames")
with Image.open(paths[0]) as first:
    # One encoding palette avoids per-frame quantization color shifts.
    palette = first.convert("RGB").quantize(colors=256, dither=Image.Dither.NONE)
frames = []
for path in paths:
    with Image.open(path) as source:
        frames.append(source.convert("RGB").quantize(palette=palette, dither=Image.Dither.NONE))
output = root / (character + "-idle.gif")
frames[0].save(output, save_all=True, append_images=frames[1:], duration=round(1000 / timing["fps"]), loop=0, disposal=2, optimize=False)
with Image.open(output) as encoded:
    duration = 0
    for i in range(encoded.n_frames):
        encoded.seek(i)
        duration += encoded.info.get("duration", 0)
    report = {"ok": duration == round(timing["durationSeconds"] * 1000), "frames": encoded.n_frames,
              "durationMs": duration, "loop": encoded.info.get("loop"), "bytes": output.stat().st_size}
(root / (character + "-idle-gif-validation.json")).write_text(json.dumps(report), encoding="utf-8")
if not report["ok"]:
    raise SystemExit("GIF duration does not match native preview")
print(json.dumps(report))
