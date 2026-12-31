import { Virtuoso } from 'react-virtuoso';
import {
  ArrowUp,
  ChevronRight,
  File as FileIcon,
  Folder,
  FolderOpen,
  HelpCircle,
  Loader2,
  TriangleAlert,
  X,
} from 'lucide-react';
import { useStore } from '../store';
import { baseName, formatBytes, formatCount, formatNumber, isWithin, sizeOf } from '../utils';
import type { SizeBasis } from '../types';
import { DeleteButton } from './DeleteButton';

type Row =
  | { kind: 'folder'; path: string; bytes: number; fileCount: number; measured: boolean }
  | { kind: 'file'; path: string; bytes: number; measured: true };

/**
 * Drill-down: the answer to "this folder is huge — which part of it?".
 *
 * Child folders carry the recursive totals the scan already computed, so moving
 * a level down costs one directory read rather than a rescan. Files are listed
 * alongside folders because the largest single item in a folder is often a file.
 */
export function FolderExplorer() {
  const explorer = useStore((s) => s.explorer);
  const sizeBasis = useStore((s) => s.sizeBasis);
  const scanRoot = useStore((s) => s.currentPath);
  const drillDown = useStore((s) => s.drillDown);
  const closeExplorer = useStore((s) => s.closeExplorer);
  const openPath = useStore((s) => s.openPath);

  if (!explorer) return null;

  const rows: Row[] = [
    ...explorer.folders.map((f) => ({
      kind: 'folder' as const,
      path: f.path,
      bytes: sizeOf(f, sizeBasis),
      fileCount: f.fileCount,
      measured: f.measured,
    })),
    ...explorer.files.map((f) => ({
      kind: 'file' as const,
      path: f.path,
      bytes: sizeOf(f, sizeBasis),
      measured: true as const,
    })),
  ].sort((a, b) => {
    // Folders of unknown size sort last: they have no size to compare, and
    // pretending they are zero would rank them alongside genuinely empty ones.
    if (a.measured !== b.measured) return a.measured ? -1 : 1;
    return b.bytes - a.bytes;
  });

  const measuredRows = rows.filter((r) => r.measured);
  const max = measuredRows.length > 0 ? measuredRows[0].bytes : 0;
  const unmeasuredCount = rows.length - measuredRows.length;
  const outsideScan = !isWithin(explorer.path, scanRoot);

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface">
      <header className="flex items-start justify-between gap-3 border-b border-hairline px-5 py-4">
        <div className="min-w-0">
          <h2 className="text-sm font-semibold">Inside this folder</h2>
          <Breadcrumb path={explorer.path} scanRoot={scanRoot} onNavigate={drillDown} />
        </div>
        <div className="flex shrink-0 items-center gap-2">
          {explorer.parentPath && (
            <button
              onClick={() => drillDown(explorer.parentPath!)}
              className="flex items-center gap-1.5 rounded-lg border border-hairline px-2.5 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised"
            >
              <ArrowUp className="h-3 w-3" />
              Up
            </button>
          )}
          <button
            onClick={() => openPath(explorer.path)}
            className="flex items-center gap-1.5 rounded-lg border border-hairline px-2.5 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised"
          >
            <FolderOpen className="h-3 w-3" />
            Explorer
          </button>
          <button
            onClick={closeExplorer}
            aria-label="Close folder view"
            className="rounded-md p-1.5 text-ink-muted transition-colors hover:text-ink"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </header>

      {outsideScan && (
        <div className="flex items-start gap-2 border-b border-hairline bg-raised/40 px-5 py-2.5 text-xs text-ink-muted">
          <HelpCircle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
          <span>
            This folder is outside the scan of <span className="text-ink-secondary">{scanRoot}</span>, so folder sizes
            here were never measured. Files are read live and are accurate.
          </span>
        </div>
      )}

      {explorer.loading ? (
        <div className="flex items-center justify-center gap-2.5 py-10 text-sm text-ink-muted">
          <Loader2 className="h-4 w-4 animate-spin" />
          Reading folder…
        </div>
      ) : explorer.error ? (
        <div className="flex items-center justify-center gap-2.5 py-8 text-sm text-ink-muted">
          <TriangleAlert className="h-4 w-4 shrink-0" style={{ color: 'var(--color-critical)' }} />
          {explorer.error}
        </div>
      ) : rows.length === 0 ? (
        <div className="py-8 text-center text-sm text-ink-muted">This folder is empty.</div>
      ) : (
        <>
          {/* Virtualized: a folder with tens of thousands of entries scrolls as
              smoothly as one with ten. */}
          <Virtuoso
            style={{ height: Math.min(rows.length * 44 + 8, 420) }}
            data={rows}
            itemContent={(_, row) => (
              <EntryRow row={row} max={max} sizeBasis={sizeBasis} onDrill={drillDown} onReveal={openPath} />
            )}
          />
          <footer className="flex items-center justify-between gap-3 border-t border-hairline px-5 py-2.5 text-xs text-ink-muted">
            <span>
              {formatCount(explorer.folders.length, 'folder')} · {formatCount(explorer.files.length, 'file')} here
              {unmeasuredCount > 0 && ` · ${formatNumber(unmeasuredCount)} not scanned`}
            </span>
            {explorer.truncatedEntries > 0 && (
              <span>{formatCount(explorer.truncatedEntries, 'smaller entry', 'smaller entries')} not shown</span>
            )}
          </footer>
        </>
      )}
    </section>
  );
}

function EntryRow({
  row,
  max,
  sizeBasis,
  onDrill,
  onReveal,
}: {
  row: Row;
  max: number;
  sizeBasis: SizeBasis;
  onDrill: (path: string) => void;
  onReveal: (path: string) => void;
}) {
  const isFolder = row.kind === 'folder';

  return (
    <div className="group flex w-full items-center gap-3 px-5 py-2 transition-colors hover:bg-raised">
      <button
        onClick={() => (isFolder ? onDrill(row.path) : onReveal(row.path))}
        title={isFolder ? `Open ${row.path}` : `Show ${row.path} in Explorer`}
        className="flex min-w-0 flex-1 items-center gap-3 text-left"
      >
        <div className="flex h-7 w-7 shrink-0 items-center justify-center rounded-md bg-raised transition-colors group-hover:bg-baseline">
          {isFolder ? (
            <Folder className="h-3.5 w-3.5 text-ink-secondary" />
          ) : (
            <FileIcon className="h-3.5 w-3.5 text-ink-muted" />
          )}
        </div>

        <div className="min-w-0 flex-1">
          <div className="flex items-center gap-1.5">
            <span className="truncate text-sm">{baseName(row.path)}</span>
            {isFolder && (
              <ChevronRight className="h-3 w-3 shrink-0 text-ink-muted opacity-0 transition-opacity group-hover:opacity-100" />
            )}
          </div>
          <div className="mt-1 h-[3px] w-full overflow-hidden rounded-full bg-raised">
            {row.measured && (
              <div
                className="h-full rounded-full"
                style={{
                  width: `${max > 0 ? (row.bytes / max) * 100 : 0}%`,
                  backgroundColor: isFolder ? 'var(--color-accent)' : 'var(--color-baseline)',
                }}
              />
            )}
          </div>
        </div>

        <div className="shrink-0 text-right">
          {row.measured ? (
            <>
              <div className="text-sm font-medium tabular-nums">{formatBytes(row.bytes)}</div>
              <div className="text-xs text-ink-muted tabular-nums">
                {isFolder
                  ? formatCount(row.fileCount, 'file')
                  : sizeBasis === 'allocated'
                    ? 'on disk'
                    : 'file size'}
              </div>
            </>
          ) : (
            // Never a number here: this folder was not part of the scan, and "0 B"
            // would be a measurement Topiary never made.
            <>
              <div className="text-sm text-ink-muted">—</div>
              <div className="text-xs text-ink-muted">not scanned</div>
            </>
          )}
        </div>
      </button>
      <DeleteButton path={row.path} />
    </div>
  );
}

/**
 * Path segments, clickable only as far up as the scan root. Navigating above it
 * lands in folders the scan never measured, where every size reads as unknown —
 * so the breadcrumb stops rather than inviting it.
 */
function Breadcrumb({
  path,
  scanRoot,
  onNavigate,
}: {
  path: string;
  scanRoot: string;
  onNavigate: (path: string) => void;
}) {
  const segments = path.split('\\').filter(Boolean);

  return (
    <div className="mt-0.5 flex flex-wrap items-center gap-1 text-xs text-ink-muted">
      {segments.map((segment, index) => {
        const target = segments.slice(0, index + 1).join('\\') + (index === 0 ? '\\' : '');
        const isLast = index === segments.length - 1;
        const navigable = !isLast && isWithin(target, scanRoot);

        return (
          <span key={target} className="flex items-center gap-1">
            {index > 0 && <ChevronRight className="h-3 w-3" />}
            {navigable ? (
              <button onClick={() => onNavigate(target)} className="transition-colors hover:text-ink-secondary">
                {segment}
              </button>
            ) : (
              <span
                className={isLast ? 'text-ink-secondary' : 'opacity-60'}
                title={isLast ? undefined : `Outside the scan of ${scanRoot}`}
              >
                {segment}
              </span>
            )}
          </span>
        );
      })}
    </div>
  );
}
