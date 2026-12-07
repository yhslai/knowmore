# kmdoc

Instant fuzzy doc lookup: press a shortcut, type `SDL_Ev`, hit Enter.

- **Daemon** (`kmdoc.exe`): tray icon + global hotkey + a pre-built hidden search window + in-memory index.
- **Client** (`kmdoc.exe show|guess|…`): same Native AOT exe; sends one message over a named pipe and exits (~15 ms).
- Config: `kmdoc.json` (sources, filters, guess rules, hotkey; git-ignored, created from [`kmdoc.example.json`](kmdoc.example.json) on first run). `${SHARED_KB}` comes from knowmore's `SHARED_KNOWLEDGE_BASE`.

## Build

```powershell
dotnet test                                              # matcher / filter / guesser / config / real-SDL tests
dotnet publish src/Kmdoc -c Release -r win-x64 -o bin   # -> kmdoc/bin/kmdoc.exe; a running daemon picks it up
```

The daemon never runs from `bin\`: it copies `bin\` to `%LOCALAPPDATA%\kmdoc\run\<stamp>\` and relaunches from there, so publishing is never blocked. It watches `bin\kmdoc.exe` and, when a new build lands, starts it (`daemon --after <pid>`, which waits for the old one to exit) and quits. `kmdoc daemon --in-place` skips the copy (e.g. for debugging).

## Autostart

`"autostart": true` in `kmdoc.json` (or the tray's "Start at login", or `kmdoc autostart on|off`) adds `"…\bin\kmdoc.exe" daemon` to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, which Explorer runs at login. The daemon watches `kmdoc.json` and re-applies hotkey, sources and autostart on save. `kmdoc autostart` shows the state, including when it's disabled in Task Manager → Startup apps (that toggle wins).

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

Combined aliases used by Zed guessing: `houpy` (= `hpy` or `py`), `cssdl` (= `dotnet` or `sdl`).

Fine-grained filters come from per-source `tagRules` (path glob relative to the root, kind, name regex → extra tags), so new filters are a config edit. Ranking priors: .NET types by member count and namespace depth, Houdini nodes by context (SOP first), API entries above guides.

Lookup speed (92k entries, AOT build, `kmdoc bench`): median 1.2 ms per keystroke, p95 6 ms, worst ~9 ms on 2–3 letter queries. Techniques: per-entry character-set bitmask rejection, incremental narrowing when the query grows, cached filter scopes over tag bitsets, histogram top-K (no full sort), pooled buffers and low-latency GC (no collections while typing).

CLI: `kmdoc search QUERY` (one-off, no daemon), `kmdoc bench [queries…]` (per-keystroke timings), `kmdoc show [text]`, `kmdoc reload`, `kmdoc quit`. Log: `%LOCALAPPDATA%\kmdoc\kmdoc.log`.

## Zed

[`zed/tasks.example.json`](zed/tasks.example.json) is a global task (copy it to `%APPDATA%\Zed\tasks.json` and set the command path to your `kmdoc\bin\kmdoc.exe`) that runs `kmdoc guess` with the cursor position; the daemon reads the file, takes the (dotted) identifier under the cursor and applies the first matching `guess` rule's filters. Bind it in `keymap.json`:

```json
{ "context": "Editor", "bindings": { "f1": ["task::Spawn", { "task_name": "kmdoc: look up" }] } }
```

## Adding a source type

Implement `IDocSource` (`src/Kmdoc.Core/Sources`), register it in `IndexBuilder.Known`, add a `sources` entry.

## Local help servers

A source can declare `localServer` (`command`, `args`, `url` with `{path}`, `startOnLaunch`). kmdoc starts it hidden on the first open of one of its pages (or at launch with `"startOnLaunch": true`), stops it after `idleMinutes` (default 30) without use, waits for it before opening a page, reuses one that is already answering on that port (e.g. Houdini's own), falls back to the online page if it can't start, and stops the servers it started on exit. Houdini uses this because its help is `.txt` wiki markup that only its server can render (~600 MB while running, ~3 s to boot, ~1–1.5 s per page render).
