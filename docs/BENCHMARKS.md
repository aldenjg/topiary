# Benchmarks

Every performance number in Topiary's documentation comes from `Topiary.Bench`
and can be reproduced. Numbers that have not been measured are marked as not
measured rather than estimated.

## The harness

```bash
dotnet run --project Topiary.Bench -c Release -- <path> [options]
```

| Option | Meaning |
|---|---|
| `--engine auto\|mft\|walker` | which engine to use (default: `auto`, which prefers MFT when available) |
| `--runs <n>` | repeat the scan `n` times |
| `--exclude <name>` | exclude a folder name (repeatable) |
| `--largest <n>` | how many largest-file entries to retain (default 500) |
| `--json` | machine-readable output |

It reports elapsed time (min / median / max), file and folder counts, both size
totals, peak working set, and the coverage summary — so a timing can always be
checked against what was actually scanned. A run that skipped half the volume is
not a fast run.

## Methodology

**Warm cache** is the repeatable measurement and the one quoted by default.
Windows caches directory metadata aggressively, so the second and later runs
reflect steady-state behaviour.

```bash
dotnet run --project Topiary.Bench -c Release -- "C:\" --engine walker --runs 3
# quote the median of runs 2..n
```

**Cold cache** needs the standby list cleared between runs, which needs elevation
and a tool Windows does not ship:

1. Get [RAMMap](https://learn.microsoft.com/sysinternals/downloads/rammap) or
   `EmptyStandbyList.exe`.
2. From an elevated prompt, before each run:
   ```powershell
   EmptyStandbyList.exe workingsets
   EmptyStandbyList.exe standbylist
   ```
3. Run the benchmark with `--runs 1` and repeat, clearing between runs.

A reboot works too and is more thorough, but only gives you one reading per boot.
Do not quote run 1 of a multi-run invocation as a cold figure unless the cache was
actually cleared first — the harness prints a reminder to that effect.

**Report the machine.** Scan time on a spinning disk and on an NVMe SSD differ by
an order of magnitude, and directory-walk time scales with file count, not bytes.
A benchmark without the volume's file count is not comparable to anything.

**Build Release.** Debug builds are not representative.

**Quiesce the machine.** Antivirus real-time scanning, indexing, and backup agents
all contend for the same metadata. Note in the result if they were active — on the
reference machine below they were.

## Reference results

Machine: `DESKTOP-OGQ4KU6`, 12 logical processors, NVMe SSD, Windows 10 build
19045. Volume `C:` — 465.2 GB NTFS, 1,767,123 files in 621,944 folders, real-time
antivirus active. Measured 2026-08-26 with the current `main`.

### Standard scan (Win32 directory walk, no elevation)

| Target | Runs | Warm elapsed (median) | Files | Peak working set |
|---|---|---|---|---|
| `C:\` | 3 | **~19.2 s** | 1,767,123 | 608 MB |
| `C:\Program Files` | 3 | **~0.20 s** | 114,676 | 64 MB |

Coverage on the `C:\` run, reported by the harness:

```
Unreadable      92 folders
Junctions       99 not followed
Hard links      44,885 counted once
Logical size    354.2 GB
Size on disk    356.8 GB
Indexed folders 621,853
```

The 44,885 deduplicated hard links are the reason `WinSxS` no longer needs to be
excluded to keep the total believable.

These figures replace earlier ones of ~30 s and 584 MB, taken before the walker
was moved off the calling thread. The workers used to be invoked directly and
yielded back to the caller's context every few buffer reads; running them on the
thread pool instead roughly halved elapsed time on both targets.

Note that this volume is a live system drive and grows between runs — file counts
above differ by a few hundred from earlier measurements for that reason alone.
Treat differences under a second, or under ~10% of peak memory, as machine noise
rather than as a change in the code.

### Fast scan (raw NTFS master file table)

**Not measured.** The reference machine could not run an elevated process during
measurement. The MFT reader is exercised for correctness by CI (GitHub's Windows
runners are elevated) but its timing has not been recorded, so no figure is
quoted. To measure it yourself, from an elevated prompt:

```powershell
dotnet run --project Topiary.Bench -c Release -- "C:\" --engine mft --runs 3
```

The MFT path reads the file table in a few large sequential reads instead of one
directory open per folder, so it is expected to be substantially faster — but
"expected" is not a benchmark, and this file will only carry a number once one has
been taken.

## Cross-checking the engines

The two engines scan the same volume and must agree. Running both and comparing
is the cheapest correctness check available:

```powershell
dotnet run --project Topiary.Bench -c Release -- "C:\" --engine walker --json > walker.json
dotnet run --project Topiary.Bench -c Release -- "C:\" --engine mft    --json > mft.json
```

They will not match exactly, and the differences are explainable rather than
worrying:

- The MFT reader sees the whole volume including folders the walker cannot open,
  so its totals are slightly higher.
- The MFT reader counts alternate data streams towards allocated size; the walker
  sees only the main stream's allocation.
- The volume changes between runs. On a live system drive, tens of megabytes of
  drift over a minute is normal.

A difference of several gigabytes is a bug worth investigating; a difference of
tens of megabytes is the machine doing its job.

## A note on the numbers this file replaced

Earlier versions of the README and internal notes carried a benchmark table
claiming whole-drive scans in 8–15 seconds with 50–150 MB of memory, alongside a
second, different table elsewhere in the repository. Neither had a harness behind
it. The figures above are heavier — roughly 600 MB for this volume — and they are
real.
