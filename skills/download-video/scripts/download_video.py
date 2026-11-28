#!/usr/bin/env python3
# /// script
# requires-python = ">=3.10"
# dependencies = [
#     "yt-dlp[default]",
#     "gallery-dl",
#     "requests",
#     "beautifulsoup4",
# ]
# ///
"""Download videos (yt-dlp) and images/galleries (gallery-dl) from YouTube, Reddit, X, Streamtape, and more.

Designed to be agent-friendly: progress is suppressed by default, and each finished
file is reported on stdout as a line `DOWNLOADED: <absolute path>`.

Run it with `uv run download_video.py ...`: uv installs the dependencies listed above
into a cached environment automatically. ffmpeg/ffprobe must be on PATH for merging
video+audio streams and for `--frames`.
"""

from __future__ import annotations

import argparse
import json
import re
import os
import shlex
import shutil
import subprocess
import sys
from pathlib import Path
from urllib.parse import urlparse

DEFAULT_COOKIE_BROWSER = os.environ.get("DOWNLOAD_VIDEO_COOKIE_BROWSER", "firefox")
# yt-dlp's login-required errors always point at --cookies; the rest cover bot checks and gated content.
AUTH_ERROR_RE = re.compile(r"--cookies|login|log in|sign in|authenticat|not a bot|age.restrict|private", re.IGNORECASE)
# yt-dlp errors meaning "this post has no video": hand the URL to gallery-dl instead.
NO_VIDEO_RE = re.compile(r"no video|unsupported url|no media found|not a video|does not contain", re.IGNORECASE)
CHILD_ENV = {**os.environ, "PYTHONUTF8": "1", "PYTHONIOENCODING": "utf-8"}
STREAMTAPE_HOSTS = ("streamtape.com", "streamtape.net", "streamtape.to", "streamta.pe")


def is_streamtape(url: str) -> bool:
    host = (urlparse(url).hostname or "").lower()
    return any(host == h or host.endswith("." + h) for h in STREAMTAPE_HOSTS)


def resolve_streamtape(url: str) -> str:
    """Streamtape hides the direct link in page scripts, which yt-dlp can't extract."""
    import requests
    from bs4 import BeautifulSoup

    page = url.replace("/e/", "/v/")
    try:
        response = requests.get(page, timeout=30)
        response.raise_for_status()
    except requests.RequestException as e:
        raise RuntimeError(f"Could not fetch Streamtape page {page}: {e}") from e

    html = response.text
    script = re.search(r"document\.getElementById\('norobotlink'\)\.innerHTML = (.+?);", html)
    token = re.search(r"token=([^&']+)", script.group(1)) if script else None
    div = BeautifulSoup(html, "html.parser").select_one("div#ideoooolink[style='display:none;']")
    if not (token and div):
        raise RuntimeError(f"Could not extract a direct link from Streamtape URL: {url}")
    return f"https:/{div.get_text()}&token={token.group(1)}&dl=1s"


def check_dependencies(args: argparse.Namespace) -> bool:
    """Report missing pieces with install hints. Returns False when the run can't work at all."""
    missing_py = []
    for module, package in (("yt_dlp", "yt-dlp"), ("gallery_dl", "gallery-dl"), ("requests", "requests"), ("bs4", "beautifulsoup4")):
        try:
            __import__(module)
        except ImportError:
            missing_py.append(package)
    if missing_py:
        print(
            f"MISSING: Python packages {', '.join(missing_py)}.\n"
            "  Run this script with uv, which installs them automatically: uv run download_video.py ...\n"
            "  Install uv: https://docs.astral.sh/uv/getting-started/installation/ "
            "(Windows: winget install astral-sh.uv; macOS: brew install uv)\n"
            f"  Or install them into this Python: {sys.executable} -m pip install {' '.join(missing_py)}",
            file=sys.stderr,
        )
        return False

    if not (shutil.which("ffmpeg") and shutil.which("ffprobe")):
        print(
            "MISSING: ffmpeg/ffprobe not on PATH. Videos may download without merged audio, and --frames won't work.\n"
            "  Install: winget install Gyan.FFmpeg (Windows), brew install ffmpeg (macOS), sudo apt install ffmpeg (Debian/Ubuntu).",
            file=sys.stderr,
        )
        if args.frames:
            return False
    return True


def format_selector(args: argparse.Namespace) -> str:
    if args.format:
        return args.format
    if args.audio_only:
        return "ba/b"
    if args.max_height:
        h = args.max_height
        return f"bv*[height<={h}]+ba/b[height<={h}]/bv*+ba/b"
    return "bv*+ba/b"


def build_command(args: argparse.Namespace, url: str, target: str, out_dir: Path) -> list[str]:
    cmd = [sys.executable, "-m", "yt_dlp", "--ignore-config"]

    if args.cookies_from_browser:
        cmd += ["--cookies-from-browser", args.cookies_from_browser]

    if args.info:
        cmd += ["--dump-single-json", "--skip-download", "--flat-playlist"]
        cmd += ["--yes-playlist" if args.playlist else "--no-playlist"]
        return cmd + args.extra + [target]

    template = args.filename or "%(title).150B [%(id)s].%(ext)s"
    if args.playlist:
        template = "%(playlist_title|playlist)s/%(playlist_index)03d - " + template

    cmd += [
        "-P", str(out_dir),
        "-o", template,
        "-f", format_selector(args),
        "--yes-playlist" if args.playlist else "--no-playlist",
        "--windows-filenames",
        "--no-mtime",
        "--print", "after_move:DOWNLOADED: %(filepath)s",
    ]

    if args.audio_only:
        cmd += ["-x", "--audio-format", args.audio_format]
    else:
        cmd += ["--merge-output-format", "mp4"]

    if args.subs:
        cmd += ["--write-subs", "--write-auto-subs", "--sub-langs", args.subs, "--convert-subs", "srt"]

    if not args.progress:
        cmd += ["--no-progress", "--quiet", "--no-warnings"]

    if is_streamtape(url) and not args.filename:
        # The direct link has no useful metadata, so name the file after the page id.
        parts = urlparse(url).path.strip("/").split("/")
        page_id = parts[1] if len(parts) > 1 else "video"
        cmd[cmd.index("-o") + 1] = f"streamtape_{page_id}.%(ext)s"

    return cmd + args.extra + [target]


def summarize_info(raw: str) -> str:
    info = json.loads(raw)
    keys = ["id", "title", "uploader", "duration", "upload_date", "webpage_url", "extractor", "_type"]
    summary = {k: info[k] for k in keys if k in info}
    if info.get("_type") == "playlist":
        summary["entries"] = len(info.get("entries") or [])
    size = info.get("filesize") or info.get("filesize_approx")
    if size:
        summary["approx_size_mb"] = round(size / 1_000_000, 1)
    formats = info.get("formats") or []
    heights = sorted({f["height"] for f in formats if f.get("height")})
    if heights:
        summary["available_heights"] = heights
    return json.dumps(summary, ensure_ascii=False, indent=2)


def run_yt_dlp(cmd: list[str], stream_stdout: bool) -> tuple[int, str, str]:
    """Run yt-dlp, echoing stdout live when requested. Returns (code, stdout, stderr)."""
    proc = subprocess.Popen(
        cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        text=True, encoding="utf-8", errors="replace", env=CHILD_ENV,
    )
    out_lines: list[str] = []
    assert proc.stdout is not None and proc.stderr is not None
    for line in proc.stdout:
        out_lines.append(line)
        if stream_stdout:
            sys.stdout.write(line)
            sys.stdout.flush()
    err = proc.stderr.read()
    return proc.wait(), "".join(out_lines), err


def probe_duration(path: Path) -> float | None:
    result = subprocess.run(
        ["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", str(path)],
        capture_output=True, text=True,
    )
    try:
        return float(result.stdout.strip())
    except ValueError:
        return None


def extract_frames(video: Path, count: int) -> list[Path]:
    duration = probe_duration(video)
    if not duration:
        print(f"WARNING: could not read duration of {video}; no frames extracted", file=sys.stderr)
        return []
    frame_dir = video.with_name(video.stem + "_frames")
    frame_dir.mkdir(exist_ok=True)
    frames: list[Path] = []
    for i in range(count):
        t = duration * (i + 0.5) / count
        out = frame_dir / f"frame_{i + 1:02d}_{t:07.2f}s.png"
        subprocess.run(
            ["ffmpeg", "-v", "error", "-y", "-ss", f"{t:.3f}", "-i", str(video), "-frames:v", "1", str(out)],
            capture_output=True,
        )
        if out.exists():
            frames.append(out)
    return frames


def gallery_dl_command(args: argparse.Namespace, url: str, out_dir: Path, cookies: str | None) -> list[str]:
    cmd = [sys.executable, "-m", "gallery_dl", "--config-ignore"]
    cmd += ["-g"] if args.info else ["-D", str(out_dir)]
    if cookies:
        cmd += ["--cookies-from-browser", cookies]
    return cmd + [url]


def run_gallery_dl(args: argparse.Namespace, url: str, out_dir: Path) -> int:
    def attempt(cookies: str | None) -> tuple[int, list[str], str]:
        result = subprocess.run(
            gallery_dl_command(args, url, out_dir, cookies),
            capture_output=True, text=True, encoding="utf-8", errors="replace", env=CHILD_ENV,
        )
        lines = [ln.strip() for ln in result.stdout.splitlines() if ln.strip()]
        return result.returncode, lines, result.stderr

    code, lines, err = attempt(args.cookies_from_browser)
    if (code != 0 or not lines) and not args.cookies_from_browser and not args.no_auto_cookies:
        print(f"NOTE: retrying image download with {DEFAULT_COOKIE_BROWSER} cookies", file=sys.stderr)
        code, lines, err = attempt(DEFAULT_COOKIE_BROWSER)

    if code != 0 or not lines:
        sys.stderr.write(err[-2000:])
        print(f"ERROR: no video or images could be downloaded from {url}", file=sys.stderr)
        return code or 1

    if args.info:
        print(json.dumps({"type": "images", "webpage_url": url, "count": len(lines), "urls": lines}, indent=2))
        return 0
    # gallery-dl prefixes files it skipped because they already exist with "# ".
    for path in dict.fromkeys(line.removeprefix("# ").strip() for line in lines):
        print(f"DOWNLOADED: {path}")
    return 0


def run_one(args: argparse.Namespace, url: str, out_dir: Path) -> int:
    if args.images:
        return run_gallery_dl(args, url, out_dir)

    target = url
    if is_streamtape(url):
        try:
            target = resolve_streamtape(url)
        except RuntimeError as e:
            print(f"ERROR: {e}", file=sys.stderr)
            return 1

    cmd = build_command(args, url, target, out_dir)
    code, out, err = run_yt_dlp(cmd, stream_stdout=not args.info)

    if code != 0 and not args.cookies_from_browser and not args.no_auto_cookies and AUTH_ERROR_RE.search(err):
        print(f"NOTE: login required; retrying with {DEFAULT_COOKIE_BROWSER} cookies", file=sys.stderr)
        args.cookies_from_browser = DEFAULT_COOKIE_BROWSER
        cmd = build_command(args, url, target, out_dir)
        args.cookies_from_browser = None
        code, out, err = run_yt_dlp(cmd, stream_stdout=not args.info)

    if code != 0 and not is_streamtape(url) and NO_VIDEO_RE.search(err):
        print("NOTE: no video found; trying an image/gallery download", file=sys.stderr)
        return run_gallery_dl(args, url, out_dir)

    sys.stderr.write(err)
    if code != 0:
        print(f"ERROR: yt-dlp failed (exit {code}) for {url}", file=sys.stderr)
        return code

    if args.info:
        print(summarize_info(out))
        return 0

    if args.frames:
        for line in out.splitlines():
            if line.startswith("DOWNLOADED: "):
                for frame in extract_frames(Path(line[len("DOWNLOADED: "):].strip()), args.frames):
                    print(f"FRAME: {frame}")
    return 0


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Download videos (yt-dlp) or images/galleries (gallery-dl) from YouTube, Reddit, X, Streamtape, ...",
        epilog="Run with `uv run download_video.py ...`. Extra yt-dlp options: --ytdlp-args \"--limit-rate 2M\" (or after `--` when not called through PowerShell).",
    )
    parser.add_argument("urls", nargs="+", help="Video page URL(s).")
    parser.add_argument("-o", "--output-dir", default=".", help="Output directory (default: current directory).")
    parser.add_argument("--filename", help="yt-dlp output template, e.g. 'clip.%%(ext)s'.")
    parser.add_argument("--images", action="store_true", help="Download images/galleries with gallery-dl, skipping yt-dlp. Done automatically when a post has no video.")
    parser.add_argument("--audio-only", action="store_true", help="Extract audio only.")
    parser.add_argument("--audio-format", default="mp3", help="Audio format with --audio-only (default: mp3).")
    parser.add_argument("--max-height", type=int, help="Limit video resolution, e.g. 720 or 1080.")
    parser.add_argument("-f", "--format", help="Raw yt-dlp format selector (overrides other quality options).")
    parser.add_argument("--subs", metavar="LANGS", help="Also download subtitles as .srt, e.g. 'en.*,ja'.")
    parser.add_argument("--playlist", action="store_true", help="Download the whole playlist instead of a single video.")
    parser.add_argument("--cookies-from-browser", metavar="BROWSER", help="Always use this browser's cookies. By default the tool retries with Firefox cookies only when a site asks for a login.")
    parser.add_argument("--no-auto-cookies", action="store_true", help="Never fall back to browser cookies.")
    parser.add_argument("--frames", type=int, metavar="N", help="After downloading, extract N evenly spaced PNG frames next to the video (for looking at its content).")
    parser.add_argument("--info", action="store_true", help="Print a metadata summary as JSON without downloading.")
    parser.add_argument("--ytdlp-args", metavar="ARGS", default="", help="Extra yt-dlp options as one string, e.g. \"--download-sections '*1:00-2:30'\".")
    parser.add_argument("--progress", action="store_true", help="Show yt-dlp progress and warnings.")

    argv = sys.argv[1:]
    extra: list[str] = []
    if "--" in argv:
        idx = argv.index("--")
        argv, extra = argv[:idx], argv[idx + 1:]
    args = parser.parse_args(argv)
    args.extra = shlex.split(args.ytdlp_args) + extra
    return args


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    args = parse_args()
    if not check_dependencies(args):
        return 2
    out_dir = Path(args.output_dir).expanduser().resolve()
    if not args.info:
        out_dir.mkdir(parents=True, exist_ok=True)

    failures = 0
    for url in args.urls:
        if run_one(args, url, out_dir) != 0:
            failures += 1
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
