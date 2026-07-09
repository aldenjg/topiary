import { Loader2, Square, CheckCircle2 } from 'lucide-react';
import { useStore } from '../store';
import { buildCategorySlices, formatBytes, formatDuration, formatNumber, isDriveRoot } from '../utils';

/**
 * The hero card: headline usage number and an iPhone-style segmented
 * category bar with legend. Live-updates while a scan streams in.
 */
export function StorageOverview() {
  const { currentPath, isScanning, hasResults, progress, byExtension, drives, elapsedMs, cancelScan } = useStore();

  const drive = isDriveRoot(currentPath)
    ? drives.find((d) => d.root.toUpperCase().startsWith(currentPath.trim().toUpperCase().slice(0, 2)))
    : undefined;

  // Against drive capacity when scanning a whole drive (shows free space),
  // otherwise proportions of what was scanned.
  const capacity = drive ? drive.totalBytes : progress.bytesTotal;
  const freeBytes = drive ? drive.freeBytes : 0;
  const slices = buildCategorySlices(byExtension, progress.bytesTotal);
  const hasSlices = slices.length > 0 && capacity > 0;

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface p-6">
      <div className="flex items-baseline justify-between gap-4">
        <div className="min-w-0">
          <div className="text-sm text-ink-muted">
            {drive ? `${drive.label || 'Local Disk'} (${drive.root.slice(0, 2)})` : currentPath}
          </div>
          <div className="mt-1 flex flex-wrap items-baseline gap-x-2">
            <span className="text-4xl font-semibold tracking-tight">{formatBytes(progress.bytesTotal, 1)}</span>
            <span className="text-sm text-ink-muted">
              {drive
                ? `of ${formatBytes(drive.totalBytes)} used · ${formatBytes(drive.freeBytes)} free`
                : isScanning ? 'scanned so far' : 'scanned'}
            </span>
          </div>
        </div>

        {isScanning && (
          <button
            onClick={cancelScan}
            className="flex shrink-0 items-center gap-2 rounded-lg border border-hairline px-3 py-2 text-sm text-ink-secondary transition-colors hover:border-critical/50 hover:text-critical"
          >
            <Square className="h-3.5 w-3.5" />
            Stop
          </button>
        )}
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
                  title={`${slice.label} — ${formatBytes(slice.bytes)} (${formatNumber(slice.fileCount)} files)`}
                />
              );
            })}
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
            {freeBytes > 0 && (
              <div className="flex items-center gap-1.5 text-xs">
                <span className="h-2 w-2 rounded-full border border-baseline" style={{ backgroundColor: 'var(--color-cat-free)' }} />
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
              Scanning — {formatNumber(progress.filesScanned)} files
              {progress.filesPerSec > 0 && ` · ${formatBytes(progress.bytesTotal)} · ${formatNumber(Math.round(progress.filesPerSec))} files/sec`}
            </span>
          </>
        ) : hasResults ? (
          <>
            <CheckCircle2 className="h-3.5 w-3.5 text-good" />
            <span>
              Scanned {formatNumber(progress.filesScanned)} files in {formatDuration(elapsedMs)}
            </span>
          </>
        ) : null}
      </div>
    </section>
  );
}
