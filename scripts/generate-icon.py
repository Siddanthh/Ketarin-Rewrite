"""Optionally regenerate the Windows icon from its checked-in SVG using Inkscape.

The supplied ICO is checked in, so neither Inkscape nor Python is needed to build
or run Ketarin. Pass --inkscape if the executable is not on PATH.
"""
import argparse
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--inkscape", default=shutil.which("inkscape"))
parser.add_argument("--target", choices=["desktop", "cli"], default="desktop")
args = parser.parse_args()
if not args.inkscape:
    parser.error("Install Inkscape or specify --inkscape. The existing ICO is unchanged.")

sizes = (16, 24, 32, 48, 64, 128, 256)
project, name = ("Ketarin.Desktop", "ketarin") if args.target == "desktop" else ("Ketarin.Cli", "ketarin-cli")
source = ROOT / project / "Assets" / (name + ".svg")
with tempfile.TemporaryDirectory() as folder:
    images = []
    for size in sizes:
        png = Path(folder) / f"icon-{size}.png"
        subprocess.run([args.inkscape, str(source), "--export-type=png",
                        f"--export-filename={png}", f"--export-width={size}",
                        f"--export-height={size}"], check=True)
        data = png.read_bytes()
        if data[:8] != b'\x89PNG\r\n\x1a\n' or struct.unpack(">II", data[16:24]) != (size, size):
            raise ValueError(f"Invalid PNG rendered at {size}px")
        images.append(data)
    offset = 6 + 16 * len(images)
    header = bytearray(struct.pack("<HHH", 0, 1, len(images)))
    for size, image in zip(sizes, images):
        header.extend(struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(image), offset))
        offset += len(image)
    (ROOT / project / (name + ".ico")).write_bytes(header + b"".join(images))
