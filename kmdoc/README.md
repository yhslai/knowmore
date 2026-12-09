# kmdoc

Instant fuzzy doc lookup: press a shortcut, type `SDL_Ev`, hit Enter.

- **Daemon** (`kmdoc.exe`): tray icon + global hotkey + a pre-built hidden search window + in-memory index.
- **Client** (`kmdoc.exe show|guess|…`): same Native AOT exe; sends one message over a named pipe and exits (~15 ms).
- Config: `~/.config/kmdoc/kmdoc.json` (sources, filters, guess rules, hotkey), created from [`kmdoc.example.json`](kmdoc.example.json) by the installer, which fills in `SHARED_KB` (knowmore's `SHARED_KNOWLEDGE_BASE`) and `HFS` (newest Houdini). Never overwritten; kmdoc reloads it on save.

## Install

In PowerShell 7 with the .NET 11 SDK (plus the C++ build tools Native AOT needs):

```powershell
./install.ps1              # build + install (or update); starts kmdoc if it isn't running
./install.ps1 -Uninstall   # remove app, PATH command and login entry (config is kept)
```

The `kmdoc` on PATH only talks to the daemon; when the daemon has to start, it launches the installed app. If the PATH copy is busy (an editor task running it) during an update, the installer renames it aside instead of failing.

## Where things are

**Installed** (by `install.ps1`; `-Uninstall` removes all but the config):

| What | Where | Notes |
|---|---|---|
| App | `%LOCALAPPDATA%\Programs\kmdoc\` | `kmdoc.exe` + `libSkiaSharp.dll`, `libHarfBuzzSharp.dll`, `av_libglesv2.dll` (UI). Replaced on each install. |
| `kmdoc` command | `~/.local/bin/kmdoc.exe` | Same exe, on PATH; client commands only. Busy old copies are left as `.kmdoc.exe.*.old` and cleaned up next install. |
| Config | `~/.config/kmdoc/kmdoc.json` | Hotkey, autostart, vars, sources, filters, guess rules. Created once from [`kmdoc.example.json`](kmdoc.example.json); edit freely, kmdoc reloads on save (tray → *Edit config*). `KMDOC_CONFIG` overrides the path. |
| Login entry | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` → value `kmdoc` | Kept in sync with `"autostart"`. |

**Created while running** (`%LOCALAPPDATA%\kmdoc\`, safe to delete when kmdoc isn't running):

| What | Where | Notes |
|---|---|---|
| Log | `kmdoc.log` | Startup, index stats, requests, focus/help-server events. Reset at 1 MB. Tray → *Open log*. |
| Running copy | `run\<build stamp>\` | The daemon runs from here so the app folder stays replaceable; older copies are removed on start. |
| Download cache | `cache\<source id>.objects.inv` | Online inventories (Python docs), refreshed weekly, used offline. |

**Elsewhere:**

| What | Where | Notes |
|---|---|---|
| Zed task | `%APPDATA%\Zed\tasks.json` | From [`zed/tasks.example.json`](zed/tasks.example.json); runs `kmdoc guess` via PATH. |
| Zed key binding | `%APPDATA%\Zed\keymap.json` | `f1` → `task::Spawn` "kmdoc: look up" (see [Zed](#zed)). |
| Doc sources | wherever `kmdoc.json` points (`root`) | Read-only; nothing is written next to the docs. |
| Houdini help server | `${HFS}\bin\hhelp.exe` | Started on demand, port 48626, stopped after `idleMinutes`. |

**In this repo** (`kmdoc/`):

| Path | What |
|---|---|
| `install.ps1` | Build + install / update / uninstall |
| `kmdoc.example.json` | Config template (the real config is never in the repo) |
| `src/Kmdoc.Core/` | Matcher, query/filter parsing, index, config, sources (`Sources/`), editor guesser |
| `src/Kmdoc/` | The exe: daemon (tray, hotkey, window, help servers, self-update) and client commands |
| `tests/Kmdoc.Tests/` | Unit tests + real-docs tests (skip sources missing on the machine) |
| `zed/tasks.example.json` | Zed task template |

## Develop

```powershell
dotnet test       # matcher / filters / guesser / config / real-docs tests (real-doc tests skip sources that aren't on the machine)
./install.ps1     # try the change: the running daemon restarts into the new build within ~2 s
```

The daemon never runs from the install folder: it copies it to `%LOCALAPPDATA%\kmdoc\run\<stamp>\` and relaunches from there, so installing is never blocked. It watches the installed `kmdoc.exe`; when a different build lands, it starts it (`daemon --after <pid>`, which waits for the old one to exit) and quits. Re-installing an unchanged build doesn't restart anything. `kmdoc daemon --in-place` skips the copy (debugging). `kmdoc bench [queries…]` prints per-keystroke search timings.

## Autostart

`"autostart": true` in `kmdoc.json` (or the tray's "Start at login", or `kmdoc autostart on|off`) adds `"…\Programs\kmdoc\kmdoc.exe" daemon` to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, which Explorer runs at login. The daemon watches `kmdoc.json` and re-applies hotkey, sources and autostart on save. `kmdoc autostart` shows the state, including when it's disabled in Task Manager → Startup apps (that toggle wins).

## Use

| Action | |
|---|---|
| `Alt+F1` (`hotkey` in kmdoc.json) | open / close the search box |
| type | live fuzzy results; `SDL.E` → `SDL_Event`…, `ROS` → `ReadOnlySpan` |
| `sdl Render`, `Render \fn`, `\sdl3_image` | filters; a finished filter word becomes a chip, Backspace on an empty box removes it |
| `↑ ↓ PgUp PgDn Ctrl+N/P` | move |
| `Enter` / `Ctrl+Enter` | open local doc / open online URL |
| `Esc` | hide |

Every tag is a filter, and filters combine with AND. `filters` in `kmdoc.json` adds aliases (an alias can expand to several tags, meaning any of them).

## Sources

| Source (`type`) | Filters | Opens |
|---|---|---|
| SDL3 wiki (`sdlwiki`) | `sdl`, `c`, `sdl3`, `sdl3_image`/`img`, `ttf`, `mixer`, `net`; kinds `fn` `struct` `enum` `enumerator` `macro` `type` | local HTML |
| Houdini help (`houdini`) | `hou` (all), `hnode` (node reference) + contexts `sop` `obj` `dop` `lop` `top` `cop` `vop` `rop`…, `hpy` (HOM / Python API), `apex`, `vex`, `hscript`, `pdg`, `solaris`, `kinefx`, `hguide`, `hold` (older node versions, ranked below current ones) | local, via Houdini's `hhelp serve` (started on first use, stopped after 30 idle minutes or on exit); Ctrl+Enter = sidefx.com |
| .NET (`dotnet-xml`, SDK IntelliSense XML) | `dotnet`, `cs`; kinds `type` `method` `property` `field` `event` `ctor` `operator` | learn.microsoft.com |
| Blender 4.5 manual (`sphinx`, local `objects.inv`) | `blender`, `bl`; kinds `page` `op` `prop` `term` `section` | local HTML |
| Python 3.14 (`sphinx`, online `objects.inv`, cached weekly) | `py`, `python`; kinds `module` `class` `function` `method` `attribute` `exception` … | docs.python.org |
| Slang core-module reference + user guide (`markdown`, local clones of `shader-slang/stdlib-reference` and `shader-slang/slang` `docs/`) | `slang`, `sguide` (user guide); kinds `attribute` `struct` `typealias` `interface` `enum` `extension` `property` `decl` (reference), `page` `section` (guide) | docs.shader-slang.org |

Combined aliases used by Zed guessing: `houpy` (= `hpy` or `py`), `cssdl` (= `dotnet` or `sdl`).

Fine-grained filters come from per-source `tagRules` (path glob relative to the root, kind, name regex → extra tags), so new filters are a config edit. Ranking priors: .NET types by member count and namespace depth, Houdini nodes by context (SOP first), API entries above guides.

Lookup speed (92k entries, AOT build, `kmdoc bench`): median 1.2 ms per keystroke, p95 6 ms, worst ~9 ms on 2–3 letter queries. Techniques: per-entry character-set bitmask rejection, incremental narrowing when the query grows, cached filter scopes over tag bitsets, histogram top-K (no full sort), pooled buffers and low-latency GC (no collections while typing).

CLI: `kmdoc search QUERY` (one-off, no daemon), `kmdoc show [text]`, `kmdoc reload`, `kmdoc quit`. Log: `%LOCALAPPDATA%\kmdoc\kmdoc.log`.

## Zed

[`zed/tasks.example.json`](zed/tasks.example.json) is a global task (copy it to `%APPDATA%\Zed\tasks.json`; it runs `kmdoc` from PATH through `cmd`, ~40 ms per lookup) that runs `kmdoc guess` with the cursor position; the daemon reads the file, takes the (dotted) identifier under the cursor and applies the first matching `guess` rule's filters. Bind it in `keymap.json`:

```json
{ "context": "Editor", "bindings": { "f1": ["task::Spawn", { "task_name": "kmdoc: look up" }] } }
```

## Adding a source type

Implement `IDocSource` (`src/Kmdoc.Core/Sources`), register it in `IndexBuilder.Known`, add a `sources` entry.

## Local help servers

A source can declare `localServer` (`command`, `args`, `url` with `{path}`, `startOnLaunch`). kmdoc starts it hidden on the first open of one of its pages (or at launch with `"startOnLaunch": true`), stops it after `idleMinutes` (default 30) without use, waits for it before opening a page, reuses one that is already answering on that port (e.g. Houdini's own), falls back to the online page if it can't start, and stops the servers it started on exit. Houdini uses this because its help is `.txt` wiki markup that only its server can render (~600 MB while running, ~3 s to boot, ~1–1.5 s per page render).
