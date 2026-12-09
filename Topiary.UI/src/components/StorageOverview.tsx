import { Loader2, Square, CheckCircle2, Info } from 'lucide-react';
import { useStore } from '../store';
import {
  SIZE_BASIS_HINT,
  buildCategorySlices,
  describeCoverage,
  formatBytes,
  formatCount,
  formatDuration,
  formatNumber,
  isDriveRoot,
} from '../utils';
import { SizeBasisToggle } from './SizeBasisToggle';

/**
 * The hero card: headline usage number and a segmented category bar with legend.
 * Live-updates while a scan streams in.
 *
 * When the scan is comparable with the drive (whole drive, size on disk), the
 * headline is the drive's used space as Windows reports it — a figure we can
 * state outright rather than a sum that would silently omit whatever the scan
 * could not attribute. How much of it the scan did attribute to files is on the
 * line below, and the remainder is a named slice in the bar; nothing is implied
 * to be measured that was not. Anywhere else the headline is the scan's own
 * total, labelled as measured.
 */
export function StorageOverview() {
  const {
    currentPath,
    isScanning,
    hasResults,
    progress,
    byExtension,
    drives,
    elapsedMs,
    coverage,
    sizeBasis,
    cancelScan,
  } = useStore();

  const drive = isDriveRoot(currentPath)
    ? drives.find((d) => d.root.toUpperCase().startsWith(currentPath.trim().toUpperCase().slice(0, 2)))
    : undefined;

  const scanned = sizeBasis === 'allocated' ? progress.allocatedBytesTotal : progress.bytesTotal;
  const driveUsed = drive ? drive.totalBytes - drive.freeBytes : 0;

  // Only "size on disk" is comparable with what Windows reports as used space —
  // file lengths are a different quantity and would make the bar lie.
  const comparableWithDrive = Boolean(drive) && sizeBasis === 'allocated';
  const capacity = comparableWithDrive ? drive!.totalBytes : scanned;
  const freeBytes = comparableWithDrive ? drive!.freeBytes : 0;

  const slices = buildCategorySlices(byExtension, scanned, sizeBasis);
  const hasSlices = slices.length > 0 && capacity > 0;

  const coverageNote = describeCoverage(coverage);

  // Space Windows counts as used that this scan did not attribute to any file:
  // filesystem metadata, excluded folders, unreadable folders.
  // Windows' used-space figure, except on the rare volume where the scan measured
  // more than it (compression accounting, or files written during the scan) — the
  // headline must never come out below the part we can name.
  const headline = comparableWithDrive ? Math.max(driveUsed, scanned) : scanned;
  const unattributed = comparableWithDrive ? Math.max(0, driveUsed - scanned) : 0;
  const unattributedShare = driveUsed > 0 ? unattributed / driveUsed : 0;

  // Worth a sentence once it is more than rounding: the headline is the drive's
  // used space, so the reader is owed the size of the part no file explains.
  const showGap = comparableWithDrive && !isScanning && unattributedShare > 0.005;
  const isPartial = !coverage || !coverage.isComplete;

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface p-6">
      <div className="flex items-baseline justify-between gap-4">
        <div className="min-w-0">
          <div className="text-sm text-ink-muted">
            {drive ? `${drive.label || 'Local Disk'} (${drive.root.slice(0, 2)})` : currentPath}
          </div>
          <div className="mt-1 flex flex-wrap items-baseline gap-x-2">
            <span className="text-4xl font-semibold tracking-tight">{formatBytes(headline, 1)}</span>
            <span className="text-sm text-ink-muted">
              {comparableWithDrive
                ? `used · ${formatBytes(drive!.freeBytes)} free of ${formatBytes(drive!.totalBytes)}`
                : isScanning
                  ? 'measured so far'
                  : 'measured'}
            </span>
          </div>
          <div className="mt-1 text-xs text-ink-muted" title={SIZE_BASIS_HINT[sizeBasis]}>
            {comparableWithDrive && scanned < headline
              ? `Space occupied on disk · ${formatBytes(scanned)} attributed to files${isScanning ? ' so far' : ''}`
              : sizeBasis === 'allocated'
                ? 'Space occupied on disk'
                : 'Sum of file lengths'}
          </div>
        </div>

        <div className="flex shrink-0 items-center gap-2">
          <SizeBasisToggle />
          {isScanning && (
            <button
              onClick={cancelScan}
              className="flex items-center gap-2 rounded-lg border border-hairline px-3 py-2 text-sm text-ink-secondary transition-colors hover:border-critical/50 hover:text-critical"
            >
              <Square className="h-3.5 w-3.5" />
              Stop
            </button>
          )}
        </div>
      </div>

      {/* Segmented category bar — 2px surface gaps, rounded outer ends */}
      <div className="mt-5">
        {hasSlices ? (
          <div className="flex h-4 w-full gap-[2px] overflow-hidden rounded-md">
            {slices.map((slice) => {
              const fraction = slice.bytes / capacity;
              if (fraction < 0.002) return null; // sliver-thin segments read as noise; the legend carries them
              return (
                <div
                  key={slice.id}
                  className="h-full transition-[width] duration-500 ease-out"
                  style={{ width: `${fraction * 100}%`, backgroundColor: slice.color }}
                  title={`${slice.label} — ${formatBytes(slice.bytes)} (${formatCount(slice.fileCount, 'file')})`}
                />
              );
            })}
            {unattributed > 0 && (
              <div
                className="h-full"
                style={{
                  width: `${(unattributed / capacity) * 100}%`,
                  backgroundImage:
                    'repeating-linear-gradient(45deg, var(--color-baseline) 0 4px, var(--color-raised) 4px 8px)',
                }}
                title={`Not attributed to any file — ${formatBytes(unattributed)}`}
              />
            )}
            {freeBytes > 0 && (
              <div
                className="h-full flex-1"
                style={{ backgroundColor: 'var(--color-cat-free)' }}
                title={`Free — ${formatBytes(freeBytes)}`}
              />
            )}
          </div>
        ) : (
          <div className="animate-shimmer h-4 w-full rounded-md" />
        )}

        {/* Legend — every category with its value, so nothing depends on hover */}
        {hasSlices && (
          <div className="mt-3 flex flex-wrap gap-x-5 gap-y-1.5">
            {slices.map((slice) => (
              <div key={slice.id} className="flex items-center gap-1.5 text-xs">
                <span className="h-2 w-2 rounded-full" style={{ backgroundColor: slice.color }} />
                <span className="text-ink-secondary">{slice.label}</span>
                <span className="text-ink-muted tabular-nums">{formatBytes(slice.bytes)}</span>
              </div>
            ))}
            {unattributed > 0 && (
              <div className="flex items-center gap-1.5 text-xs">
                <span
                  className="h-2 w-2 rounded-full border border-baseline"
                  style={{
                    backgroundImage:
                      'repeating-linear-gradient(45deg, var(--color-baseline) 0 2px, var(--color-raised) 2px 4px)',
                  }}
                />
                <span className="text-ink-secondary">Not attributed</span>
                <span className="text-ink-muted tabular-nums">{formatBytes(unattributed)}</span>
              </div>
            )}
            {freeBytes > 0 && (
              <div className="flex items-center gap-1.5 text-xs">
                <span
                  className="h-2 w-2 rounded-full border border-baseline"
                  style={{ backgroundColor: 'var(--color-cat-free)' }}
                />
                <span className="text-ink-secondary">Free</span>
                <span className="text-ink-muted tabular-nums">{formatBytes(freeBytes)}</span>
              </div>
            )}
          </div>
        )}
      </div>

      {/* Status line */}
      <div className="mt-4 flex items-center gap-2 text-sm text-ink-muted">
        {isScanning ? (
          <>
            <Loader2 className="h-3.5 w-3.5 animate-spin text-accent" />
            <span>
              Scanning — {formatCount(progress.filesScanned, 'file')}
              {progress.filesPerSec > 0 &&
                ` · ${formatBytes(scanned)} · ${formatNumber(Math.round(progress.filesPerSec))} files/sec`}
            </span>
          </>
        ) : hasResults ? (
          <>
            <CheckCircle2 className="h-3.5 w-3.5 text-good" />
            <span>
              Scanned {formatCount(progress.filesScanned, 'file')} in {formatDuration(elapsedMs)}
            </span>
          </>
        ) : null}
      </div>

      {/* What this measurement does not cover. Shown whenever it is not exact. */}
      {(coverageNote || showGap) && (
        <div className="mt-3 flex items-start gap-2 rounded-lg border border-hairline bg-raised/40 px-3 py-2.5 text-xs text-ink-muted">
          <Info className="mt-0.5 h-3.5 w-3.5 shrink-0" />
          <div className="space-y-1">
            <div className="font-medium text-ink-secondary">
              {isPartial ? 'This is a partial measurement' : 'What this number covers'}
            </div>
            {showGap && (
              <div>
                {formatBytes(unattributed)} of it is not attributed to any file here — filesystem structures, volume
                shadow copies kept by System Restore, and anything the scan could not read.
              </div>
            )}
            {coverageNote && <div>{coverageNote}.</div>}
            {coverage && !coverage.countsHardLinksOnce && (
              <div>
                Hard-linked files are counted once per path in this mode, so shared system files may be counted more
                than once.
              </div>
            )}
          </div>
        </div>
      )}
    </section>
  );
}
