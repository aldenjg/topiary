import { useEffect, useRef, useState } from 'react';
import { ChevronDown, Settings } from 'lucide-react';
import { useStore } from '../store';
import { driveAccounting } from '../tree';
import { formatBytes, hasBridge, pathKey } from '../utils';
import { ContextMenu } from './ContextMenu';

/** What to scan, the button that does it, and how full that drive is. */
export function Toolbar({
  target,
  onTarget,
  onSettings,
}: {
  target: string;
  onTarget: (path: string) => void;
  onSettings: () => void;
}) {
  const { drives, currentPath, isScanning, hasResults, progress, startScan, cancelScan, browseForFolder } = useStore();
  const [menuAt, setMenuAt] = useState<{ x: number; y: number } | null>(null);
  const address = useRef<HTMLFormElement>(null);

  const path = target.trim();
  const isRescan = hasResults && pathKey(path) === pathKey(currentPath);

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key !== 'F5') return;
      event.preventDefault();
      if (hasResults && !isScanning) startScan(currentPath);
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [hasResults, isScanning, currentPath, startScan]);

  const { drive, used } = driveAccounting({ currentPath, drives, progress });
  const showSummary = isScanning || hasResults;

  return (
    <header className="flex h-11 shrink-0 items-center gap-2 bg-surface px-2">
      <form
        ref={address}
        className="flex w-[380px] min-w-0"
        onSubmit={(event) => {
          event.preventDefault();
          if (path && !isScanning) startScan(path);
        }}
      >
        <input
          type="text"
          value={target}
          onChange={(event) => onTarget(event.target.value)}
          onFocus={(event) => event.target.select()}
          disabled={isScanning}
          placeholder="Drive or folder"
          aria-label="Drive or folder to scan"
          spellCheck={false}
          className="field flex-1 rounded-r-none disabled:text-ink-muted"
        />
        <button
          type="button"
          aria-label="Choose a drive or folder"
          aria-haspopup="menu"
          disabled={isScanning}
          onClick={() => {
            const box = address.current!.getBoundingClientRect();
            setMenuAt({ x: box.left, y: box.bottom + 2 });
          }}
          className="btn rounded-l-none border-l-0 px-1.5"
        >
          <ChevronDown className="h-3.5 w-3.5" />
        </button>
      </form>
      {menuAt && (
        <ContextMenu
          at={menuAt}
          onClose={() => setMenuAt(null)}
          items={[
            ...drives.map((d) => ({
              label: `${d.label || 'Local Disk'} (${d.root.slice(0, 2)})`,
              shortcut: `${formatBytes(d.freeBytes)} free`,
              onClick: () => onTarget(d.root),
            })),
            null,
            { label: 'Choose a folder…', disabled: !hasBridge(), onClick: browseForFolder },
          ]}
        />
      )}

      {isScanning ? (
        <button onClick={cancelScan} className="btn w-20">
          Stop
        </button>
      ) : (
        <button
          onClick={() => startScan(path)}
          disabled={!path}
          title={isRescan ? 'Scan again (F5)' : undefined}
          className="btn btn-primary w-20"
        >
          {isRescan ? 'Rescan' : 'Scan'}
        </button>
      )}

      {showSummary && (
        <div className="flex min-w-0 items-center gap-3 truncate pl-3 tabular-nums">
          {drive ? (
            <>
              <span>
                <b className="font-semibold">{formatBytes(used)}</b> used of {formatBytes(drive.totalBytes)}
              </span>
              <span className="h-2 w-28 shrink-0 bg-field" aria-hidden>
                <span className="block h-full bg-share" style={{ width: `${(used / drive.totalBytes) * 100}%` }} />
              </span>
              <span className="text-ink-secondary">{formatBytes(drive.freeBytes)} free</span>
            </>
          ) : (
            <span>
              <b className="font-semibold">{formatBytes(used)}</b> on disk{isScanning && ' so far'}
            </span>
          )}
        </div>
      )}

      <div className="ml-auto flex shrink-0 items-center gap-2">
        {!hasBridge() && <span className="text-xs text-folder">Demo: sample data</span>}
        <button onClick={onSettings} aria-label="Settings" title="Settings" className="btn btn-quiet">
          <Settings className="h-4 w-4" />
        </button>
      </div>
    </header>
  );
}
