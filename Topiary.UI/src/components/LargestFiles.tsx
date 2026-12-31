import { useState } from 'react';
import { File as FileIcon, FolderOpen } from 'lucide-react';
import { useStore } from '../store';
import { baseName, formatBytes, parentPath, sizeOf } from '../utils';
import { DeleteButton } from './DeleteButton';

const COLLAPSED = 8;

/**
 * The single biggest files in the scan. "C:\Users is 90 GB" rarely tells you what
 * to do; "this one virtual disk is 18 GB" usually does.
 */
export function LargestFiles() {
  const { largestFiles, sizeBasis, isScanning, openPath } = useStore();
  const [expanded, setExpanded] = useState(false);

  const sorted = [...largestFiles].sort((a, b) => sizeOf(b, sizeBasis) - sizeOf(a, sizeBasis));
  const shown = expanded ? sorted.slice(0, 50) : sorted.slice(0, COLLAPSED);
  const max = sorted.length > 0 ? sizeOf(sorted[0], sizeBasis) : 0;

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface p-5">
      <div className="flex items-baseline justify-between gap-3">
        <div>
          <h2 className="text-sm font-semibold">Largest files</h2>
          <p className="mt-0.5 text-xs text-ink-muted">Individual files, biggest first — click to show in Explorer</p>
        </div>
        {sorted.length > COLLAPSED && (
          <button
            onClick={() => setExpanded((value) => !value)}
            className="shrink-0 text-xs text-ink-muted transition-colors hover:text-ink"
          >
            {expanded ? 'Show fewer' : `Show ${Math.min(sorted.length, 50)}`}
          </button>
        )}
      </div>

      <div className="mt-4 space-y-1">
        {sorted.length === 0 &&
          (isScanning ? (
            Array.from({ length: 5 }, (_, i) => (
              <div key={i} className="animate-shimmer h-11 rounded-lg" style={{ animationDelay: `${i * 90}ms` }} />
            ))
          ) : (
            <p className="py-4 text-center text-sm text-ink-muted">No files were found in this scan.</p>
          ))}

        {shown.map((file) => {
          const size = sizeOf(file, sizeBasis);
          return (
            <div
              key={file.path}
              className="group flex w-full items-center gap-3 rounded-lg px-2.5 py-2 transition-colors hover:bg-raised"
            >
              <button
                onClick={() => openPath(file.path)}
                title={file.path}
                className="flex min-w-0 flex-1 items-center gap-3 text-left"
              >
                <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-md bg-raised transition-colors group-hover:bg-baseline">
                  <FileIcon className="h-4 w-4 text-ink-secondary" />
                </div>

                <div className="min-w-0 flex-1">
                  <div className="flex items-center gap-1.5">
                    <span className="truncate text-sm font-medium">{baseName(file.path)}</span>
                    <FolderOpen className="h-3 w-3 shrink-0 text-ink-muted opacity-0 transition-opacity group-hover:opacity-100" />
                  </div>
                  <div className="truncate text-xs text-ink-muted">{parentPath(file.path)}</div>
                  <div className="mt-1.5 h-[3px] w-full overflow-hidden rounded-full bg-raised">
                    <div
                      className="h-full rounded-full transition-[width] duration-500 ease-out"
                      style={{
                        width: `${max > 0 ? (size / max) * 100 : 0}%`,
                        backgroundColor: 'var(--color-cat-archives)',
                      }}
                    />
                  </div>
                </div>

                <div className="shrink-0 text-right">
                  <div className="text-sm font-semibold tabular-nums">{formatBytes(size)}</div>
                  {file.bytes !== file.allocatedBytes && (
                    <div className="text-xs text-ink-muted tabular-nums">
                      {sizeBasis === 'allocated'
                        ? `${formatBytes(file.bytes)} long`
                        : `${formatBytes(file.allocatedBytes)} on disk`}
                    </div>
                  )}
                </div>
              </button>
              <DeleteButton path={file.path} />
            </div>
          );
        })}
      </div>
    </section>
  );
}
