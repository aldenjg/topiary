# What Topiary measures

A disk analyzer is only useful if its numbers mean something specific. This
document states exactly what Topiary counts, what it does not, and why the two
totals it reports differ.

## Two sizes, and why both exist

Every file has two sizes, and for the files people usually hunt for they differ a
lot.

**Logical size** is the file's length — the number Explorer shows in its *Size*
column, and the number you would get by reading the file end to end.

**Allocated size** is the space the volume actually gave the file — Explorer's
*Size on disk*. Topiary reads it from the filesystem
(`FILE_ID_BOTH_DIR_INFO.AllocationSize` for the directory walk, the `$DATA`
attribute's allocated size for the MFT reader) rather than estimating it.

They diverge in both directions:

| Case | Logical | Allocated | Why |
|---|---|---|---|
| Ordinary 100 KB file, 4 KB clusters | 100 KB | 100 KB (rounded up) | cluster rounding |
| Tiny file (a few hundred bytes) | 300 B | **0** | it fits inside its MFT record and takes no clusters of its own |
| Sparse virtual disk (`.vhdx`) | 40 GB | **2 GB** | only written regions are allocated |
| NTFS-compressed file | 500 MB | **180 MB** | stored compressed |
| OneDrive cloud placeholder | 4 GB | **~0** | the content is not on this machine |
| File with alternate data streams | 4 KB | **8 KB** | the extra streams occupy clusters too |

**Only allocated size can be compared with free space.** Topiary defaults to it,
and every list shows *Size on disk* and *Size* in columns next to each other, so
the difference is visible instead of hidden. Sorting by one of them also makes it
the basis for the percentages.

### Alternate data streams

The MFT reader adds every `$DATA` stream's allocated size, named streams included,
so a file's *Size on disk* accounts for alternate data streams even though its
*Size* — like Explorer's — reports only the main stream. The directory walk sees
only what the filesystem reports for the directory entry, which is the main
stream's allocation.

## Hard links

`C:\Windows\WinSxS` is largely hard links: the same file data reachable through
several paths. Adding up path-by-path counts that data once per link and produces
a total that can exceed the size of the disk. This is why many analyzers quietly
exclude `WinSxS`, which makes "scan complete" untrue.

Topiary counts the data once instead:

- The **MFT reader** is link-aware by construction: one MFT record is one file,
  however many directory entries point at it.
- The **directory walk** remembers each file id it has counted and skips repeats.
  This costs roughly 40 bytes of memory per file and is reported in the coverage
  summary as *N hard links counted once*.

Which path a deduplicated file is attributed to is whichever one the scan reached
first, so a hard-linked file's size lands in exactly one folder. That folder can
differ between runs. Every tool that deduplicates has this property.

Deduplication can be turned off (`ScanRequest.DeduplicateHardLinks`), in which
case the coverage summary reports `countsHardLinksOnce: false` and the UI says
shared files may be counted more than once.

## Exclusions

**Topiary applies no exclusions of its own.** Earlier versions always skipped
`WinSxS`, `Package Cache`, `.git`, `node_modules`, `$Recycle.Bin` and
`System Volume Information`, even when the caller asked for nothing to be
excluded — which made "scan complete" mean "scan complete except for the parts we
decided you did not want", while the result was still compared against total drive
capacity.

Exclusions now only exist when a caller supplies them, and even then the excluded
subtree is still walked and measured. Its size appears in the coverage report as
excluded rather than vanishing from the total.

## "Not scanned" is not zero

Drill-down lists the folders inside whatever you opened. Some of them the scan
never reached: a folder that was excluded, one that could not be read, one created
since the scan, or one outside the folder you scanned. Those report **no size at
all** rather than zero bytes — an empty folder and an unmeasured folder are
different facts, and showing "0 B" for both would state the wrong one.

The folder tree starts at the scan root for the same reason. Everything above it is
unmeasured by definition, so there is no way to navigate there.

## What the treemap leaves out

The treemap draws whatever is at least 1/40,000 of the scan: about 9 MB on a drive
with 360 GB in use. Smaller files are drawn together by type within their folder where
that makes something big enough to see. Whatever is still too small is a grey area
marked "smaller items", at its true size, so a folder is never drawn smaller than it
is. On the reference machine that grey is 12% of `C:`.

A scan keeps a total for every folder but not a list of every file, so the files are
read when the map is drawn. Two things follow:

- A file that changed since the scan has its current size, inside a folder that still
  has its scanned one.
- A folder of hard links lists more than it was charged for, because the data is
  counted once (see below). Its files are scaled to fit. The folder keeps its measured
  area, and pointing at a file gives the file's real size.

Space that belongs to no file has a row in the folder tree and no area in the map.

## Which link a hard-linked file is filed under

A file with several hard links is counted once, under one of them. When you scan a
whole volume it does not matter which. When you scan a subfolder it matters a great
deal: the file has to be found through the link that lies inside the folder you
asked about, and the path shown has to be that same link — not whichever name NTFS
happened to list first. Reporting one and counting the other would produce a
correct total next to a path that opens somewhere else entirely.

## Coverage: what a scan did not count

Every scan reports a coverage record, and the UI turns it into a sentence
whenever the scan was not exact:

| Field | Meaning |
|---|---|
| `excludedBytes` / `excludedFiles` / `excludedDirectories` | measured, but deliberately outside the total *because the caller asked* |
| `unreadableDirectories` | folders that could not be opened (permissions), with sample paths |
| `skippedReparsePoints` | junctions and symlinks not followed, so their target is counted once through its real path |
| `deduplicatedHardLinks` / `deduplicatedBytes` | shared data counted once |
| `filesystemMetadataBytes` | the filesystem's own structures — occupied, but no user file's |
| `countsHardLinksOnce` | whether the total is free of hard-link double counting |
| `allocatedSizeMeasured` | whether *Size on disk* is a real measurement |
| `isComplete` | true when nothing the caller asked for was left out |

For the MFT engine, NTFS's own metadata (`$MFT`, `$LogFile`, `$Bitmap`, `$Secure`
and friends, plus `$Extend\$UsnJrnl`, whose change journal is routinely a
gigabyte) is real occupied space that belongs to no user file. It travels in
`filesystemMetadataBytes`, not in `excludedBytes`: an exclusion is something the
*caller* asked to leave out, and folding the two together made a clean
whole-volume scan announce phantom "excluded folders". It does not make a scan
incomplete, and it is measured rather than attributed to a folder or dropped.

Only the *allocated* figure counts for a metafile. `$BadClus` carries a stream
that spans the entire volume and occupies no clusters at all, so falling back to
its logical size when nothing is allocated reported a 465 GB volume as holding
469 GB of metadata — more than the disk can physically contain. A metafile with
no allocation is either sparse or resident inside `$MFT`, whose own allocation is
already counted.

## Reconciling with Windows

When you scan a whole drive, the toolbar shows the drive's used space as Windows
reports it — `total - free`, a figure that needs no scan to be true — and the top
row of the folder tree starts from the same number. What the scan could not
attribute to files is a row of its own beneath it, **Not in any file**, so the
first level adds up to the used space. Printing the scan's own sum instead invited
a comparison against a number the app never showed. On the reference machine:

```
Drive capacity           465.2 GB
Windows reports free      87.8 GB
Windows reports used     377.4 GB
Topiary attributes       356.6 GB   to files
Not in any file           20.8 GB   (5.5%)
```

That 20.8 GB is not an error, and Topiary does not pretend it is zero. It is:

- **NTFS metadata** — `$MFT` alone is substantial on a volume with 1.8 M files
- **Volume Shadow Copy storage** — System Restore points and shadow copies live
  outside the visible file tree
- **92 folders this scan could not read** — permission-protected system state
- **Cluster slack and reserved space** the filesystem holds back

A scan that reported 377.4 GB exactly would be rounding its way to a number it did
not measure.

## Reparse points

Junctions and symlinks are not followed. Following them would double-count their
target (or, for a cycle, never finish). The target is still counted, through its
real path. The number skipped appears in the coverage report so the omission is
visible rather than silent.

## Folder sizes are recursive

A folder's reported size includes everything beneath it, as in WizTree or
WinDirStat. Drill-down uses the same recursive totals — computed once during the
scan and kept in an index — so opening a folder costs one directory read rather
than a rescan. That index is what makes drill-down instant and is the largest part
of Topiary's memory use: one entry per folder, holding its full path.
