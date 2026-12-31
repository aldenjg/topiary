# Contributing to Topiary

Thanks for taking a look. This document covers what you need to build the project
and the few conventions that matter more here than in a typical app.

## Development setup

### Prerequisites

- Windows 10 or 11 — the app is a WPF + WebView2 host over Win32/NTFS APIs
- .NET 8 SDK
- Node.js 20.19+ or 22.12+ (Vite 7 requires one of these)
- Git, and an IDE of your choice

### Getting started

```bash
git clone https://github.com/yourusername/topiary.git
cd topiary

cd Topiary.UI && npm ci && npm run build && cd ..

dotnet build
dotnet run --project Topiary.Desktop
```

### Working on the UI

The desktop host loads the **built** UI — from `ui/` next to the executable, or
`Topiary.UI/dist` walking up from the binary. It does not attach to the Vite dev
server. Two ways to iterate:

- **In the browser, with sample data.** `npm run dev`, then open
  `http://localhost:5173/?demo`. Everything renders, including drill-down, against
  a synthetic dataset. Fastest loop, but no real scanning.
- **In the app.** `npm run build`, then restart the host.

### Running the tests

```bash
dotnet test                    # engine + host
cd Topiary.UI && npm test      # store, bridge and formatting behaviour
```

### Measuring a change

If you touch a scanning engine, run the benchmark before and after and put the
numbers in the pull request:

```bash
dotnet run --project Topiary.Bench -c Release -- "C:\" --engine walker --runs 3
```

See [docs/BENCHMARKS.md](docs/BENCHMARKS.md) for the methodology. A timing without
the file count it scanned is not a measurement.

## Conventions that matter here

### Never report a number Topiary did not measure

This is the project's central commitment. If a scan skipped something, that has to
end up in `ScanCoverage` and be visible in the UI. If a total is an estimate, it
says so. Do not add an exclusion that the coverage report cannot express, and do
not compare a partial total against drive capacity as though it were complete.

Read [docs/MEASUREMENT.md](docs/MEASUREMENT.md) before changing anything that
counts bytes.

### Logical and allocated sizes are both first-class

Every stat carries both. When adding a field, carry both. When displaying one,
respect the user's `sizeBasis` choice via `sizeOf()`.

### Everything asynchronous is scoped to its scan

Batches, drill-down listings and AI answers all carry the id of the scan they
belong to, and both sides drop anything that does not match the active scan. A new
message type that relates to a scan needs its `scanId`, or a slow reply will land
in the wrong results.

### The host trusts exactly one origin

`Topiary.Desktop` acts on web messages only from the bundled UI's origin, and the
WebView cannot navigate anywhere else. Those rules live in `WebViewSecurity` and
are unit-tested. Do not widen them to make something convenient work; the UI
process is deliberately unprivileged and the elevated helper deliberately accepts
nothing but a path.

### Nothing is transmitted without consent

The AI feature must stay opt-in, must keep showing the exact payload before
sending, and `OpenAIService.BuildAnalysisInput` must remain the single source of
that text so the preview cannot drift from the request. If you change what is
sent, update [docs/PRIVACY.md](docs/PRIVACY.md) in the same commit.

### Tests skip, they do not silently pass

A test that cannot run — no elevation, no NTFS, no hard-link support — uses
`[SkippableFact]` and `Skip.IfNot(...)`. A bare `return` makes an unrun test
indistinguishable from a passing one.

## Code style

- C#: standard conventions, nullable reference types on, records for data
- Keep `Topiary.Engine` free of UI and host dependencies
- Cross-process and cross-language contracts live in `Topiary.Desktop/Messages.cs`,
  mirrored in `Topiary.UI/src/types.ts` — change both together
- Keep long work off the UI thread and cancellable
- Comment the *why*, especially where a number or a boundary is subtle

## Pull requests

1. Branch: `git checkout -b feature/your-feature-name`
2. Make the change, with tests
3. Run `dotnet test`, `npm test`, `npm run lint`
4. Describe what you changed and why; include screenshots for UI changes and
   benchmark numbers for engine changes
5. Open the pull request

Keep pull requests focused. A change to what Topiary counts is worth a PR of its
own.

## Reporting issues

Use the issue templates. Include your Windows version, the Topiary version, which
engine the scan used (shown in the status bar), and — for anything about wrong numbers
— what the coverage link in the status bar said. Settings → *Export support information*
gathers most of this; read it before attaching it.

## Code of conduct

Be respectful and constructive. Follow GitHub's community guidelines.
