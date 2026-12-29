"""Export two Resolve-compatible FCP 7 timelines from exact render cuts. Python standard library only."""
from __future__ import annotations

import argparse
import array
import csv
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import urllib.parse
import wave
import xml.etree.ElementTree as ET

FPS, WIDTH, HEIGHT, RATE = 24, 1920, 1080, 48000
SAMPLES = RATE // FPS
HEAD = '<?xml version="1.0" encoding="UTF-8"?>\n<!DOCTYPE xmeml>\n'
TRACKS = ("A1-Clicks.wav", "A2-Movement.wav")


def require(condition, hint):
    if not condition:
        raise ValueError(hint)


def field(parent, name, value=None, **attributes):
    node = ET.SubElement(parent, name, attributes)
    if value is not None:
        node.text = str(value)
    return node


def rate(node):
    speed = field(node, "rate")
    field(speed, "timebase", FPS)
    field(speed, "ntsc", "FALSE")


def timecode(parent):
    node = field(parent, "timecode")
    rate(node)
    field(node, "string", "00:00:00:00")
    field(node, "frame", 0)
    field(node, "displayformat", "NDF")


def settings(parent, picture):
    node = field(parent, "samplecharacteristics")
    if picture:
        rate(node)
        field(node, "width", WIDTH)
        field(node, "height", HEIGHT)
        field(node, "anamorphic", "FALSE")
        field(node, "pixelaspectratio", "square")
        field(node, "fielddominance", "none")
    else:
        field(node, "depth", 16)
        field(node, "samplerate", RATE)


def audio_ranges(samples):
    """Keep every sound and its release tail intact. Split long silences between events."""
    stride = SAMPLES * 2
    active = [i for i in range(len(samples) // stride)
              if any(samples[i * stride:(i + 1) * stride])]
    require(active, "Silent stem")
    spans = [[active[0], active[0] + 1]]
    for pos in active[1:]:
        if pos - spans[-1][1] > 2:
            spans.append([pos, pos + 1])
        else:
            spans[-1][1] = pos + 1
    return [(max(0, a - 1), min(len(samples) // stride, b + 1)) for a, b in spans]


def smpte(frame):
    return f"{frame // (FPS * 3600):02}:{frame // (FPS * 60) % 60:02}:{frame // FPS % 60:02}:{frame % FPS:02}"


def timeline(root, records, audio, layered, media_root):
    duration = records[-1]["end"]
    tag = "Layered" if layered else "Match"
    seq_name = "栖迁 Arca 1.3 · " + ("分层剪辑" if layered else "成片还原")
    doc = ET.Element("xmeml", version="5")
    seq = field(doc, "sequence", id="Arca13-" + tag)
    field(seq, "name", seq_name)
    field(seq, "duration", duration)
    rate(seq)
    timecode(seq)
    for shot in records:
        marker = field(seq, "marker")
        field(marker, "name", shot["id"] + " " + shot["label"])
        field(marker, "comment", " ".join(shot["heading"]))
        field(marker, "in", shot["start"])
        field(marker, "out", -1)
    media = field(seq, "media")
    video = field(media, "video")
    settings(field(video, "format"), True)
    sound = field(media, "audio")
    field(sound, "numOutputChannels", 2)
    settings(field(sound, "format"), False)
    file_ids = {}
    clip_id = 0

    def clip(track, label, src, first, last, source_in, source_length, *, picture=True, still=False):
        nonlocal clip_id
        clip_id += 1
        item = field(track, "clipitem", id=f"{tag}-clip-{clip_id}")
        if not picture:
            item.set("premiereChannelType", "stereo")
        field(item, "name", label)
        field(item, "enabled", "TRUE")
        field(item, "duration", source_length)
        rate(item)
        for key, value in (("start", first), ("end", last), ("in", source_in), ("out", source_in + last - first)):
            field(item, key, value)
        if picture:
            field(item, "alphatype", "straight" if still else "none")
            field(item, "anamorphic", "FALSE")
            field(item, "pixelaspectratio", "square")
        if still:
            field(item, "stillframe", "TRUE")
        full = src not in file_ids
        file_id = file_ids.setdefault(src, f"{tag}-file-{len(file_ids)+1}")
        ref = field(item, "file", id=file_id)
        if full:
            field(ref, "name", Path(src).name)
            url = urllib.parse.quote(media_root.rstrip("/") + "/" + src, safe="/:")
            field(ref, "pathurl", "file://localhost/" + url.lstrip("/"))
            rate(ref)
            field(ref, "duration", source_length)
            timecode(ref)
            kind = field(field(ref, "media"), "video" if picture else "audio")
            settings(kind, picture)
            if still:
                field(kind, "stillframe", "TRUE")
            if not picture:
                field(kind, "channelcount", 2)
        if not picture:
            source = field(item, "sourcetrack")
            field(source, "mediatype", "audio")
            field(source, "trackindex", 1)
        field(field(item, "logginginfo"), "description", label)

    def finish(track):
        field(track, "enabled", "TRUE")
        field(track, "locked", "FALSE")

    v1 = field(video, "track")
    v2 = field(video, "track") if layered else None
    for shot in records:
        a, b = shot["start"], shot["end"]
        label = shot["id"] + " " + shot["label"]
        src = "Plates/" + shot["filename"] if layered else "V1-Picture.mp4"
        clip(v1, label, src, a, b, 0 if layered else a, b-a if layered else duration)
        if layered:
            clip(v2, "主标题 " + " ".join(shot["heading"]), "Titles/" + shot["title"], a, b, 0, b-a, still=True)
    finish(v1)
    if layered:
        finish(v2)
    for stem, caption in zip(TRACKS, ("点按", "转场与移动")):
        track = field(sound, "track", premiereTrackType="Stereo")
        for i, (first, last) in enumerate(audio[stem]):
            clip(track, f"{caption} {i+1:02}", stem, first, last, first, duration, picture=False)
        finish(track)
        field(track, "outputchannelindex", 1)

    ET.indent(doc, space="  ")
    output = root / ("Arca-1.3-" + tag + ".xml")
    output.write_text(HEAD + ET.tostring(doc, encoding="unicode") + "\n", encoding="utf-8")
    tree = ET.parse(output)
    ids = {n.get("id") for n in tree.findall(".//file") if n.find("pathurl") is not None}
    require(len(ids) == len(file_ids), "Incomplete source table")
    require(len(tree.findall(".//marker")) == len(records), "Chapter count")
    for tr in tree.findall("./sequence/media/video/track"):
        points = [(int(i.findtext("start")), int(i.findtext("end"))) for i in tr.findall("clipitem")]
        require(points == [(s["start"], s["end"]) for s in records], "Visual cut mismatch")
    for item in tree.findall(".//clipitem"):
        a, b, ci, co = (int(item.findtext(k)) for k in ("start", "end", "in", "out"))
        require(item.find("file").get("id") in ids, "Undefined media")
        require(0 <= a < b <= duration and 0 <= ci < co <= int(item.findtext("duration")) and b-a == co-ci, "Invalid range")
    return {"timeline": output.name, "clips": clip_id, "files": len(ids)}


def read_audio(path, frames):
    with wave.open(str(path), "rb") as wav:
        require((wav.getnchannels(), wav.getsampwidth(), wav.getframerate(), wav.getnframes()) ==
                (2, 2, RATE, frames * SAMPLES), f"Wrong PCM format: {path}")
        return array.array("h", wav.readframes(wav.getnframes()))


def video_frames(encoder, path):
    args = [encoder, "-v", "error", "-xerror", "-nostdin", "-i", str(path), "-map", "0:v:0", "-progress", "pipe:1", "-f", "null", "-"]
    result = subprocess.run(args, capture_output=True, check=True, text=True)
    values = [int(line.split("=")[1]) for line in result.stdout.splitlines() if line.startswith("frame=")]
    return values[-1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("encoder")
    parser.add_argument("root", type=Path)
    parser.add_argument("--media-root", default="ARCA_MEDIA")
    args = parser.parse_args()
    root = args.root
    media = root / "Media"
    shots = json.loads((root / "shots.json").read_text(encoding="utf-8-sig"))
    frames = shots[-1]["end"]
    require(frames == 1392 and shots[0]["start"] == 0 and len(shots) == 10, "Expected 10 shots / 58 seconds")
    require(video_frames(args.encoder, media / "V1-Picture.mp4") == frames, "Picture frame count")
    mix = read_audio(root / "mix-reference.wav", frames)
    cues = {}
    for name in TRACKS:
        samples = read_audio(media / name, frames)
        cues[name] = audio_ranges(samples)
        for i, value in enumerate(samples):
            mix[i] -= value
    require(not any(mix), "Audio stems do not reconstruct the source mix.")
    with (root / "Cut-list.csv").open("w", newline="", encoding="utf-8-sig") as file:
        writer = csv.writer(file)
        writer.writerow(["镜头", "章节", "入点", "出点（不含）", "起始帧", "结束帧（不含）", "时长帧", "主标题", "底片", "标题图"])
        last = 0
        for s in shots:
            a, b = s["start"], s["end"]
            require(a == last and video_frames(args.encoder, media / "Plates" / s["filename"]) == b-a, "Gap or incorrect plate")
            title = (media / "Titles" / s["title"]).read_bytes()
            require(title[:4] == b"\x89PNG" and struct.unpack(">II", title[16:24]) == (WIDTH, HEIGHT)
                    and title[25] == 6 and len(title) > 8300, "Transparency or title data missing")
            writer.writerow([s["id"], s["label"], smpte(a), smpte(b), a, b, b-a, " ".join(s["heading"]), s["filename"], s["title"]])
            last = b
    data = {"fps": FPS, "frames": frames, "rate": RATE, "samplesPerChannel": frames*SAMPLES,
            "audioRanges": cues, "audioNullTest": True, "timelines": [
                timeline(root, shots, cues, layered, args.media_root) for layered in (False, True)],
            "media": {p.relative_to(root).as_posix():hashlib.sha256(p.read_bytes()).hexdigest()
                      for p in sorted(media.rglob("*")) if p.is_file()}}
    (root/"Media-check.json").write_text(json.dumps(data, ensure_ascii=False, indent=2),encoding="utf-8")
    print("PASS: 1392 frames / 10 synchronized shots / 10 transparent titles / stereo stems null to the sample.")
    print(data["timelines"], {k:len(v) for k,v in cues.items()})


if __name__ == "__main__":
    main()
