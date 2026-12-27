"""Build a private WebView playback cache from the player's installed game data.

Only run against a local installation. Never include the cache in a release.
Uses Oreo's own MIX and SHP readers and FFmpeg, with no online dependencies.
"""
import argparse
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import tempfile


def member(entries, name, mix_id):
    return next(entry for entry in entries if entry.id == mix_id(name))


def register(client):
    # Register only once all local media are ready, preserving unrelated client settings.
    defs = client / "Resources" / "ClientDefinitions.ini"
    original = defs.read_bytes()
    header = re.search(rb"(?im)^\[Plugins\][ \t]*(\r?\n)", original)
    if not header:
        raise ValueError("Missing [Plugins] in ClientDefinitions.ini")
    entry = b"oreo-classic=Plugins/oreo-classic"
    existing = re.search(rb"(?im)^oreo-classic[ \t]*=[^\r\n]*", original)
    if existing:
        if existing[0] != entry:
            raise ValueError("Existing oreo-classic plugin uses a different path")
        return
    at = header.end()
    updated = original[:at] + entry + header[1] + original[at:]
    with tempfile.NamedTemporaryFile(dir=defs.parent, delete=False) as tmp:
        tmp.write(updated)
    Path(tmp.name).replace(defs)


def prepare(engine, data, client, ffmpeg):
    sys.path.insert(0, str(engine.resolve()))
    from tools.mix_reader import MixArchive, mix_id
    from tools.shp_depth.source import shp_frame

    def read(archive, name):
        mix = MixArchive(data / archive)
        try:
            return mix.read(member(mix.entries, name, mix_id))
        finally:
            mix.close()

    def inside(archive):
        entries, start = MixArchive._parse(archive)

        def load(name):
            entry = member(entries, name, mix_id)
            pos = start + entry.offset
            return archive[pos:pos + entry.size]
        return load

    def encode(source, *args):
        subprocess.run([ffmpeg, "-v", "error", "-nostdin", "-y", *args],
                       input=source, check=True)

    target = client / "Plugins" / "oreo-classic" / "cache"
    if not (client / "Resources/ClientDefinitions.ini").is_file():
        raise ValueError("Expected the installed client directory")
    target.mkdir(parents=True, exist_ok=True)
    art = inside(read("ra2.mix", "neutral.mix"))
    colors = inside(read("ra2.mix", "cache.mix"))
    with tempfile.TemporaryDirectory(dir=target) as tmp:
        work = Path(tmp)
        for name, archive in [("ra2", "language.mix"), ("yr", "langmd.mix")]:
            film = read(archive, "ra2ts_l.bik")
            if not film.startswith(b"BIK") or struct.unpack_from("<II", film, 20) != (632, 570):
                raise ValueError(f"Unexpected menu film in {archive}")
            encode(film, "-i", "pipe:0", "-map", "0:v:0", "-an", "-c:v", "libx264",
                   "-preset", "veryfast", "-crf", "12", "-pix_fmt", "yuv420p",
                   "-movflags", "+faststart", str(work / (name + ".mp4")))

        # Match Oreo's shell palette selection. Decode without resizing or recoloring.
        for name, palette, frames in (
            ("sdtp", "shell", [0]),
            ("sdbtnbkgd", "shell2", [0]),
            ("sdbtm", "shell", [0]),
            ("lwscrnl", "shell", [0]),
            ("sdbtnanm", "sdbtnanm", [2, 3, 4]),
            ("sdwrnanm", "shell2", range(91)),
        ):
            sprite = art(name + ".shp")
            pal = (art if palette == "sdbtnanm" else colors)(palette + ".pal")
            if len(pal) != 768 or max(pal) > 63:
                raise ValueError("Invalid shell palette")
            rgb = bytes((x << 2) | (x >> 4) for x in pal)
            table = [rgb[n:n+3] + bytes([255 if n else 0]) for n in range(0, 768, 3)]
            _, w, h, count = struct.unpack_from("<4H", sprite)
            if w * h > 640 * 600 or count > 128:
                raise ValueError("Unexpected shell dimensions")
            pixels = []
            for frame in frames:
                indices, _ = shp_frame(sprite, frame)
                pixels.append(b"".join(table[index] for index in indices.tobytes()))
            raw = ["-f", "rawvideo", "-pixel_format", "rgba", "-video_size", f"{w}x{h}"]
            if name == "sdwrnanm":
                encode(b"".join(pixels), *raw, "-framerate", "1000/91", "-i", "pipe:0",
                       "-plays", "0", "-f", "apng", str(work / "monitor.png"))
            else:
                for frame, rgba in zip(frames, pixels):
                    suffix = str(frame) if len(frames) > 1 else ""
                    encode(rgba, *raw, "-i", "pipe:0", "-frames:v", "1",
                           str(work / (name + suffix + ".png")))
        for file in work.iterdir():
            file.replace(target / file.name)
    source = Path(__file__).resolve().parent / "Plugins" / "oreo-classic"
    for file in ("plugin.ini", "menu.js", "classic.css"):
        dst = target.parent / file
        if (source / file).resolve() != dst.resolve():
            shutil.copyfile(source / file, dst)
    register(client)
    print("Classic menu ready in", target)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("engine", type=Path, help="Oreo engine checkout")
    parser.add_argument("data", type=Path, help="Local RA2/YR data directory")
    parser.add_argument("client", type=Path, help="Installed Oreo client root")
    parser.add_argument("--ffmpeg", default=shutil.which("ffmpeg") or "ffmpeg")
    args = parser.parse_args()
    prepare(args.engine, args.data, args.client, args.ffmpeg)
