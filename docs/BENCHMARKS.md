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
19045. Volume `C:` — 465.2 GB NTFS, 1,814,741 files in 654,738 folders, real-time
antivirus active. Measured 2026-12-17 with the current `main`.

### Standard scan (Win32 directory walk, no elevation)

| Target | Runs | Warm elapsed (median) | Files | Peak working set |
|---|---|---|---|---|
| `C:\` | 3 | **~18.7 s** | 1,814,741 | 592 MB |
| `C:\Program Files` | 3 | **~0.22 s** | 116,112 | 65 MB |

Coverage on the `C:\` run, reported by the harness:

```
Unreadable      95 folders
Junctions       101 not followed
Hard links      34,908 counted once
Logical size    341.7 GB
Size on disk    344.0 GB
Indexed folders 654,644
```

The 34,908 deduplicated hard links are the reason `WinSxS` no longer needs to be
excluded to keep the total believable.

Elapsed across those three runs was 58,811 ms, 18,549 ms and 18,650 ms in some
order; the harness reports only min/median/max, so which run was which is not
recorded and the slow one is not quoted as a cold figure. Running the same target
from an *elevated* prompt is not comparable either: it reads folders an ordinary
user cannot, and `C:\Program Files` grows from 116,112 files to 165,708.

These figures replace earlier ones of ~30 s and 584 MB, taken before the walker
was moved off the calling thread. The workers used to be invoked directly and
yielded back to the caller's context every few buffer reads; running them on the
thread pool instead roughly halved elapsed time on both targets.

Note that this volume is a live system drive and grows between runs — file counts
above differ by a few hundred from earlier measurements for that reason alone.
Treat differences under a second, or under ~10% of peak memory, as machine noise
rather than as a change in the code.

### Fast scan (raw NTFS master file table)

| Target | Runs | Warm elapsed (median) | Files | Peak working set |
|---|---|---|---|---|
| `C:\` | 3 | **~12.3 s** | 1,877,979 | 1,287 MB |

Measured 2026-12-17 from an elevated prompt. Min 11,933 ms, max 12,415 ms — under
4% spread, far tighter than the directory walk's, because the work is one long
sequential read rather than a few hundred thousand metadata round-trips.

Against the walk's 18.7 s that is **about a third quicker**, and it sees more:
1,877,979 files in 696,313 folders against 1,814,741 in 654,738. Reading the file
table is not subject to the directory ACLs that leave 95 folders unreadable to the
walk, which is also part of why the size figures differ — see *Cross-checking the
engines* below.

The cost is memory: **1,287 MB against 592 MB**. The whole table is indexed, where
the walk streams a directory at a time. (Both are the peak across a three-run
invocation, so they compare like with like; a single fast scan peaks nearer
812 MB.)

Coverage on a `C:\` run:

```
Unreadable      0 folders
Junctions       0 not followed
Hard links      42,380 counted once
```

The first two zeros are facts, not omissions: nothing is unreadable because the
file table is read whole rather than opened directory by directory, and no
junction is followed because each has its own record and is never traversed. The
third used to read `0` as well, and that one was a defect — the engine already
knew which files had several directory entries, since it must pick one inside the
scan root to attribute the file to, but it never counted them. `describeCoverage`
only speaks when the count is above zero, so the effect was not a visible
contradiction but a silent omission: a fast scan told the reader nothing at all
about hard links, while the same volume walked discloses 34,908 of them. The bench
stated it outright — `Hard links 0 counted once`.

It finds **more** links than the walk's 34,908 because it can see inside the 95
directories the walk cannot open.

**This path reads the physical disk when the volume device refuses it.** On the
reference machine every read of `\\.\C:` fails with `ERROR_NOT_SUPPORTED`
(Win32 50) — at any alignment, with a page-aligned buffer, buffered or not, and on
both fixed volumes — while the very same bytes read correctly from
`\\.\PhysicalDrive0` at the partition's offset. A filter driver sits on the
volume device; the disk is a separate device stack and is not filtered. Two kernel
anti-cheat drivers are loaded here (`FACEIT.sys`, a minifilter at altitude 389451,
and Vanguard's `vgk.sys`, not a minifilter at all) and which one refuses has never
been isolated — which no longer matters, because the scan no longer depends on the
answer.

Finding the partition offset works even on the refused handle:
`IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` is a control code, not a read. A volume
spanning more than one extent gets no fallback, because a single offset would not
describe it. Both devices are validated by the `FILE` signature of MFT record 0
before a scan proceeds — a wrong partition offset reads *something*, just not the
file table.

Two things were measured on the way here and are recorded so nobody repeats them.
`FSCTL_GET_NTFS_FILE_RECORD` reads MFT records through the filesystem and works
where raw volume reads are refused, but retrieving all 3,463,936 records of `C:`
took **41.1 s** — slower than the walk it would replace, before parsing anything.
And sampling lied about it: the first 50,000 records averaged 5.82 µs each
(projecting ~20 s) and re-reading that same range gave 2.79 µs (projecting under
10 s), while the true whole-table average is 11.87 µs. A 3.4 GB MFT outgrows the
cache. Time the whole job.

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
