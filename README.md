<p align="center">
  <img src="assets/topiary-256.png" alt="" width="112" height="112">
</p>

<h1 align="center">Topiary</h1>

<p align="center">Windows disk space analyzer</p>

<p align="center">
  <a href="https://github.com/aldenjg/topiary/actions/workflows/ci.yml"><img src="https://github.com/aldenjg/topiary/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="License: MIT"></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0-512BD4" alt=".NET 8"></a>
  <a href="https://react.dev/"><img src="https://img.shields.io/badge/React-19-61DAFB" alt="React 19"></a>
</p>

Topiary answers one question — *what is using my disk, and what can I safely remove?*
— and tries hard not to overstate its own answer.

A C#/.NET 8 scanning engine does the measuring; a React UI in a WebView2 window
does the presenting. The two halves talk over a JSON message bridge.

<p align="center">
  <img src="assets/screenshot.png" width="900"
       alt="Topiary after scanning a drive: 363 GB used of 466 GB. A folder tree is opened down to AppData, each row with its share of the parent folder as a bar, its size on disk, its size and its file count. Below it a treemap draws the same folders and files to scale, coloured by file type, with the selected folder outlined.">
</p>

<p align="center">
  <sub>Sample data, labelled as such in the app itself.</sub>
</p>

> **Status: pre-1.0.** The measurement, drill-down and privacy behaviour described
> below is implemented and tested. Public releases are not code-signed yet unless
> you build them with your own certificate — see [docs/RELEASING.md](docs/RELEASING.md).

## Download

[**Releases**](https://github.com/aldenjg/topiary/releases) — Windows 10 or 11,
64-bit. The installer bundles Microsoft's WebView2 bootstrapper and runs it only
if the runtime is missing.

While Topiary is pre-1.0 every release is labelled a pre-release. Builds are
also **not code-signed yet**, so SmartScreen shows "Windows protected your PC"
on first run — choose **More info**, then **Run anyway**. Every release carries
a `.sha256` next to the installer so you can check what you received against
what was built.

Topiary installs for the current user, under `%LOCALAPPDATA%\Programs\Topiary`,
and never asks for administrator rights to install. Scanning a whole NTFS drive
asks once, for a separate helper process that reads the NTFS index directly — the
window you interact with is never elevated. Scanning a folder asks for nothing.

## What it does

- **Two size bases, both measured.** Every folder, file and file type reports both
  its logical size (Explorer's *Size*) and the space it actually occupies
  (Explorer's *Size on disk*), side by side. Sort by either. See
  [docs/MEASUREMENT.md](docs/MEASUREMENT.md) for why the difference matters.
- **Honest coverage.** Whatever a scan could not or did not count — excluded
  folders, unreadable folders, junctions it declined to follow, filesystem
  metadata — is counted separately and shown. A partial scan says it is partial.
- **Hard links counted once.** `C:\Windows\WinSxS` is mostly hard links to files
  that already exist elsewhere. Topiary counts the underlying data once instead of
  hiding the folder behind an exclusion.
- **One folder tree.** Open any folder in place to see what is inside it, with
  recursive sizes and its share of the parent. Arrow keys, Enter, Delete and right
  click do what they do in Explorer. There are also lists of the largest files,
  which can show any file in the tree, and of file types.
- **A treemap under the tree.** The same scan drawn to scale and coloured by file
  type, so one huge file stands out however deep it is buried. Click an area to find
  it in the tree; select a row to see it outlined in the map.
- **Deletes to the Recycle Bin, never past it.** Any file or folder in the results
  can be moved to the bin after a confirmation that measures it afresh. If the bin
  cannot hold it, Topiary refuses rather than deleting it for good. It also refuses
  Windows, Program Files, ProgramData, your profile's standard folders, other
  accounts' files and cloud-only files. It does not claim to have freed space,
  because nothing is freed until you empty the bin.
- **Two engines, and you do not pick.** A standard directory walk that needs no
  privileges, and a fast path that reads the NTFS master file table directly.
  Topiary decides from the path, because the table is read whole however little
  of it you asked about: that pays for a whole drive and is far slower than a
  walk for anything smaller. Topiary never asks for elevation for itself — the
  fast path runs in a short-lived elevated helper process, so the window you
  interact with stays unprivileged.
- **Optional AI suggestions.** Off by default. Nothing is transmitted until you
  have seen exactly what would be sent and agreed to it. See
  [docs/PRIVACY.md](docs/PRIVACY.md).

## Architecture

```
┌──────────────────┐    ┌────────────────────┐    ┌──────────────────┐
│ Topiary.UI       │    │ Topiary.Desktop    │    │ Topiary.Engine   │
│                  │    │                    │    │                  │
│ React 19 + Vite  │◄──►│ WPF + WebView2     │◄──►│ Win32 walker     │
│ TypeScript       │    │ JSON message bridge│    │ NTFS MFT reader  │
│ Tailwind CSS 4   │    │ asInvoker only     │    │ Coverage report  │
│ Zustand          │    │ scan-scoped ids    │    │ Drill-down index │
└──────────────────┘    └─────────┬──────────┘    └──────────────────┘
                                  │ named pipe (per scan)
                        ┌─────────▼──────────┐
                        │ elevated helper    │  same executable,
                        │ --elevated-scan    │  headless, scan-only
                        └────────────────────┘
```

| Project | What it is |
|---|---|
| `Topiary.Engine` | Scanning engines, coverage accounting, folder index, drill-down |
| `Topiary.Desktop` | WPF/WebView2 host, message bridge, settings, OpenAI client, elevated scan helper |
| `Topiary.UI` | React front end |
| `Topiary.Bench` | Headless scan runner used to produce the numbers in the docs |
| `Topiary.Engine.Tests`, `Topiary.Desktop.Tests` | xUnit suites |

## Prerequisites

- **Windows 10 or 11** — the engine uses Win32 and raw NTFS APIs
- **.NET 8 SDK**
- **Node.js 20.19+ or 22.12+** — required by Vite 7
- **WebView2 Runtime** — preinstalled on Windows 11 and current Windows 10; the
  installer bootstraps it if missing
- An **OpenAI API key** only if you want cleanup suggestions

## Build and run

```bash
git clone https://github.com/aldenjg/topiary.git
cd topiary

cd Topiary.UI && npm ci && npm run build && cd ..

dotnet build
dotnet run --project Topiary.Desktop
```

The host looks for the built UI in `ui/` next to the executable, then in
`Topiary.UI/dist` walking up from the binary. **It does not attach to the Vite dev
server** — after changing UI code, run `npm run build` again, or iterate in the
browser with the sample dataset:

```bash
cd Topiary.UI && npm run dev
# then open http://localhost:5173/?demo
```

## Tests

```bash
dotnet test                       # engine + host
cd Topiary.UI && npm test         # store and bridge behaviour
```

The .NET suites cover byte-level MFT record parsing, coverage accounting,
hard-link deduplication, allocated-size measurement, drill-down, the JSON message
contracts, the elevated-scan wire format, the WebView trust boundary, and what the
AI request does and does not contain.

Tests that need something the machine cannot provide — an elevated process for
raw MFT access, a volume that supports hard links — report as **skipped**, never
as passed. GitHub's Windows runners are elevated, so CI does exercise the MFT
path for real.

## Performance

Measured, not estimated. Run it yourself:

```bash
dotnet run --project Topiary.Bench -c Release -- "C:\" --engine walker --runs 3
```

On the reference machine (12 logical cores, NVMe SSD, Windows 10 19045; C: is a
465 GB NTFS volume holding 1.77 M files in 621 k folders):

| | Standard scan (warm cache) |
|---|---|
| Whole of `C:\` | ~19 s |
| Peak working set | ~610 MB |
| Files / folders found | 1,767,123 / 621,944 |

The fast MFT path is not benchmarked here because this machine could not run an
elevated process during measurement; the number will be added once it is measured
rather than guessed. Full methodology, caveats, and how to take a cold-cache
reading: [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

Memory is dominated by two deliberate choices: the folder index that makes
drill-down instant (one entry per folder), and the file-id set that makes
hard-link deduplication possible (one entry per file). Both are documented in
[docs/MEASUREMENT.md](docs/MEASUREMENT.md).

## Installer

```powershell
cd installer
.\build-installer.ps1 -Version 1.0.0
# -> installer\output\TopiarySetup-1.0.0.exe (+ .sha256)
```

The script publishes a self-contained build, bundles the UI, verifies the
Authenticode signature of the WebView2 bootstrapper before shipping it, signs the
binaries when a certificate is configured, and writes a checksum. It warns loudly
when it produces an unsigned build. Requires [Inno Setup 6](https://jrsoftware.org/isinfo.php).

Releases are tag-driven — see [docs/RELEASING.md](docs/RELEASING.md).

## Cleanup suggestions (optional)

Topiary can ask OpenAI to look at a scan and suggest what to clean up, using the
Responses API with strict structured outputs (`gpt-5.6-luna` by default,
overridable with `TOPIARY_OPENAI_MODEL`).

**This is off until you turn it on.** The first time you ask for suggestions, the
app shows the exact text it would transmit and asks you to agree. That text
includes **real folder paths**, which can contain your Windows user name. It never
includes individual file names or file contents. Requests are sent with
`store: false`.

Your API key is stored encrypted with Windows DPAPI in
`%APPDATA%\Topiary\settings.json` and never crosses the bridge back to the UI. A
key saved in the app takes precedence over the `OPENAI_API_KEY` environment
variable, which exists as a developer fallback.

Full details: [docs/PRIVACY.md](docs/PRIVACY.md).

## Security posture

- The window that hosts the WebView **never asks for elevation** (`asInvoker`), so
  launching Topiary normally gives it no administrator rights. `asInvoker` inherits
  whatever context it was started in, so if you deliberately launch it as
  administrator it will be — and Settings tells you which is the case. Started
  normally, it stays unprivileged for the whole session.
- The WebView cannot navigate away from its own local origin, and host messages
  from any other origin are dropped. Host object access is disabled.
- Fast scanning runs in a separate, headless, elevated instance of the same
  executable that accepts nothing but a folder to scan and exits when done. It
  never writes, deletes, or launches anything.
- Deleting takes two steps. The page asks about a path; the host checks it,
  resolves links to where they really lead, and measures it. The confirmation
  names only that request, never a path. Deletion runs with your own permissions,
  and is switched off if you started Topiary as administrator.
- Every scan carries an id; results, drill-downs and AI answers that belong to a
  scan you have left are discarded rather than displayed.

## Known limitations

- **Windows only.** Raw NTFS access and the Win32 enumeration APIs have no
  portable equivalent.
- **You do not choose the engine, and scanning a whole drive needs administrator
  rights.** Topiary reads the NTFS index for a whole NTFS drive and walks the
  directories for anything smaller. That is not a fallback: the index is read
  whole however little you asked about, so a walk of a folder is some two orders
  of magnitude quicker and asks for no rights at all. Windows prompts once per
  whole-drive scan, unless you started Topiary as administrator. Where security
  software refuses direct reads of the volume — a kernel anti-cheat driver
  usually — Topiary reads the same data from the physical disk instead, and if
  both refuse it walks the drive and tells you why.
- **Peak memory scales with file and folder count** — roughly 590 MB for a
  1.8 M-file volume. Very large volumes will use more.
- **Cloud placeholders** (OneDrive Files On-Demand) occupy almost nothing on disk
  and are reported that way; their logical size can be far larger.
- **Shadow copies and filesystem metadata** are real occupied space that no file
  accounts for. Topiary shows the gap rather than folding it into a folder.
- **Deletion is one item at a time**, on fixed drives only: USB sticks and network
  shares have no Recycle Bin. Totals on screen are not adjusted afterwards; the app
  says so and offers to scan again.
- No export and no multi-drive scanning yet.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

MIT — see [LICENSE](LICENSE).
