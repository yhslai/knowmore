---
name: download-video
description: Download and look at videos, images and galleries from links on Reddit, YouTube, X/Twitter, Vimeo, TikTok, Twitch, Bilibili, Instagram, Streamtape, Imgur, Pixiv, ArtStation, Wikimedia, or any other yt-dlp/gallery-dl supported host. Use whenever the user shares a link to a video or media post, whether they ask to download/save it OR ask a question about what's in it ("how is this made?", "what happens here?", "summarize this"). Use it instead of fetching the page, because web fetchers are often blocked (Reddit always) and can't see video anyway.
---

# Download Video

Run `scripts/download_video.py` from this skill's directory with `uv`. It wraps yt-dlp for video and gallery-dl for images/galleries, and also handles Streamtape. If a post has no video, it falls back to an image download automatically.

```powershell
uv run "<skill dir>/scripts/download_video.py" "<url>" [options]
```

`uv run` installs the Python dependencies (declared inside the script) into a cached environment on first use. Use the absolute path of this skill's directory.

Each finished file is printed as `DOWNLOADED: <absolute path>`, and each extracted frame as `FRAME: <absolute path>`. The exit code is non-zero if a URL failed.

## Missing requirements

- **`uv` not found**: tell the user to install it (`winget install astral-sh.uv` on Windows, `brew install uv` on macOS, or see https://docs.astral.sh/uv/getting-started/installation/), then retry. If uv can't be installed but Python can, `pip install yt-dlp gallery-dl requests beautifulsoup4` and run the script with `python` instead.
- **A line starting with `MISSING:`**: the script found something missing, usually ffmpeg. Pass the install hint on to the user. Without ffmpeg, a download may lack merged audio and `--frames` won't work.

## Just do it

- Don't ask before downloading a link the user shared. Don't ask before using cookies either.
- Login walls are handled automatically: when a site asks for a login (Reddit usually does), the script retries with the user's Firefox cookies and prints `NOTE: login required; retrying with firefox cookies`. The user has approved this. Set the `DOWNLOAD_VIDEO_COOKIE_BROWSER` environment variable to use another browser. On Windows, Edge and Chrome cookies usually can't be read (the database is locked while the browser runs, and Chromium encrypts it), so stick with Firefox there.
- Don't fall back to web-fetching the page for a media link. Use this script.

## Two kinds of request

**The user wants to understand or discuss the post** (how it was made, what's in it, a critique): download it to a temp directory with `--frames N`, then read the PNG frames (or the downloaded images, for an image post) with your image-reading tool and answer from what you see. A good default is `--frames 6` for a clip under a minute. Use more for longer videos, or for animation and other motion you need to follow. Add `--max-height 1080` to keep files small. Mention where the video was saved.

```powershell
uv run "<skill dir>/scripts/download_video.py" "<url>" -o "$env:TEMP\agent-videos" --frames 6 --max-height 1080
```

**The user wants the file**: download it to the folder they name with `-o`. If they don't name one, use `~/Downloads` and tell them the path. Use the current directory only when the video is clearly an asset for the current project.

## Options

| Option | Purpose |
|---|---|
| `-o, --output-dir DIR` | Output directory (default: current directory) |
| `--frames N` | After downloading, save N evenly spaced PNG frames to `<video name>_frames/` |
| `--info` | Print a JSON summary (title, duration, uploader, approx size, available heights, playlist entry count) without downloading |
| `--images` | Go straight to gallery-dl (images/galleries). Only needed when yt-dlp grabs the wrong thing, since the fallback is automatic |
| `--max-height N` | Limit resolution, e.g. `720`. The default is best quality, merged to mp4 |
| `--audio-only [--audio-format mp3]` | Extract audio only |
| `--subs LANGS` | Also save subtitles as `.srt`, e.g. `en.*` or `en,ja`. Useful for summarizing talks |
| `--playlist` | Download a whole playlist/channel tab. The default is a single video, even when the URL has `&list=` |
| `--filename TEMPLATE` | yt-dlp output template, e.g. `"clip.%(ext)s"` |
| `-f FORMAT` | Raw yt-dlp format selector (overrides quality options) |
| `--cookies-from-browser BROWSER` | Always use this browser's cookies, not only after a login error |
| `--no-auto-cookies` | Never fall back to cookies |
| `--progress` | Show yt-dlp progress output |
| `--ytdlp-args "ARGS"` | Pass anything else to yt-dlp as one string, e.g. `--ytdlp-args '--download-sections "*0:30-1:00"'`. Don't use a bare `--` separator: PowerShell swallows it |

Always quote URLs: `&` and `?` break unquoted shell arguments.

## When it fails

- **Login error even after the cookie retry**: the user probably isn't logged in to that site in Firefox. Tell them to log in there and say you'll retry.
- **Reddit image/gallery posts fail with `blocked by network security`**: gallery-dl's Reddit access needs a one-time OAuth login. Ask the user to run `uvx gallery-dl oauth:reddit` and follow the browser prompt, then retry. Until then, ask for a screenshot. Don't try to get around the block (e.g. by faking a user agent).
- **Extraction errors on a site that used to work** (`Unable to extract`, `Sign in to confirm you're not a bot`, HTTP 403): yt-dlp is probably outdated. Rerun with `uv run --upgrade-package yt-dlp "<skill dir>/scripts/download_video.py" ...` (use `--upgrade-package gallery-dl` for image failures).
- **Unsupported URL**: neither tool has an extractor for the site. Tell the user.

For a long video or a playlist (over ~30 minutes or several GB), run `--info` first and confirm before downloading the whole thing.
