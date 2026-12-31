import { useEffect, useRef, useState } from 'react';
import { useStore } from '../store';
import { driveAccounting } from '../tree';
import { describeCoverage, formatBytes, formatCount, formatDuration, formatNumber } from '../utils';

/** Scan progress and totals on the left; what the scan did not cover on the right. */
export function StatusBar() {
  const { isScanning, hasResults, progress, elapsedMs, scanEngine, scanEngineDetail } = useStore();

  return (
    <footer className="flex h-[26px] shrink-0 items-center justify-between gap-4 border-t border-hairline bg-surface px-3 text-xs text-ink-secondary tabular-nums">
      {isScanning ? (
        <span role="status" className="truncate">
          Scanning: {formatCount(progress.filesScanned, 'file')}, {formatBytes(progress.allocatedBytesTotal)}
          {progress.filesPerSec > 0 && `, ${formatNumber(Math.round(progress.filesPerSec))} files/s`}
        </span>
      ) : hasResults ? (
        <span className="truncate" title={scanEngineDetail}>
          {formatCount(progress.filesScanned, 'file')} in {formatCount(progress.dirsScanned, 'folder')}. {scanEngine}{' '}
          took {formatDuration(elapsedMs)}.
        </span>
      ) : (
        <span>Ready</span>
      )}
      {hasResults && !isScanning && <CoverageButton />}
    </footer>
  );
}

/**
 * Always says in words whether the scan was partial; the detail is a click away.
 * A total with something missing must not look like one without.
 */
function CoverageButton() {
  const { coverage, currentPath, drives, progress } = useStore();
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const onPointer = (event: MouseEvent) => {
      if (!box.current?.contains(event.target as Node)) setOpen(false);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') setOpen(false);
    };
    window.addEventListener('mousedown', onPointer);
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('mousedown', onPointer);
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [open]);

  const { unattributed } = driveAccounting({ currentPath, drives, progress });
  const isPartial = !coverage?.isComplete;
  const details = describeCoverage(coverage)?.split(' · ') ?? [];
  if (unattributed > 0)
    details.unshift(
      `${formatBytes(unattributed)} of the used space is not in any file here: filesystem structures, ` +
        'copies kept by System Restore, and anything the scan could not read',
    );
  if (coverage && !coverage.countsHardLinksOnce)
    details.push('Hard-linked files are counted once per path, so shared system files may be counted more than once');

  if (details.length === 0) return <span>{isPartial ? 'Partial scan' : 'Everything was counted'}</span>;

  return (
    <div ref={box} className="relative shrink-0">
      <button
        onClick={() => setOpen(!open)}
        aria-expanded={open}
        className={`underline decoration-dotted underline-offset-2 hover:text-ink ${isPartial ? 'text-folder' : ''}`}
      >
        {isPartial ? 'Partial scan: details' : 'What this scan covers'}
      </button>
      {open && (
        <div className="selectable absolute right-0 bottom-6 z-30 w-[440px] border border-baseline bg-surface p-3 shadow-lg shadow-black/50">
          <ul className="space-y-2">
            {details.map((detail) => (
              <li key={detail}>{detail}.</li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}
