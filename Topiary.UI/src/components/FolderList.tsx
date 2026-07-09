import { FolderOpen, ArrowUpRight } from 'lucide-react';
import { useStore } from '../store';
import { baseName, formatBytes, formatNumber } from '../utils';

/**
 * Largest folders (recursive sizes), each row clickable to reveal in Explorer.
 * The thin proportion bar is scaled to the largest folder shown.
 */
export function FolderList() {
  const { topFolders, isScanning, openPath } = useStore();
  const folders = topFolders.slice(0, 12);
  const max = folders.length > 0 ? folders[0].bytes : 0;

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface p-5">
      <h2 className="text-sm font-semibold">Largest folders</h2>
      <p className="mt-0.5 text-xs text-ink-muted">Sizes include everything inside — click to open in Explorer</p>

      <div className="mt-4 space-y-1">
        {folders.length === 0 && isScanning &&
          Array.from({ length: 6 }, (_, i) => (
            <div key={i} className="animate-shimmer h-11 rounded-lg" style={{ animationDelay: `${i * 90}ms` }} />
          ))}

        {folders.map((folder) => (
          <button
            key={folder.path}
            onClick={() => openPath(folder.path)}
            className="group flex w-full items-center gap-3 rounded-lg px-2.5 py-2 text-left transition-colors hover:bg-raised"
            title={folder.path}
          >
            <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-md bg-raised transition-colors group-hover:bg-baseline">
              <FolderOpen className="h-4 w-4 text-ink-secondary" />
            </div>

            <div className="min-w-0 flex-1">
              <div className="flex items-center gap-1.5">
                <span className="truncate text-sm font-medium">{baseName(folder.path)}</span>
                <ArrowUpRight className="h-3 w-3 shrink-0 text-ink-muted opacity-0 transition-opacity group-hover:opacity-100" />
              </div>
              <div className="truncate text-xs text-ink-muted">{folder.path}</div>
              <div className="mt-1.5 h-[3px] w-full overflow-hidden rounded-full bg-raised">
                <div
                  className="h-full rounded-full transition-[width] duration-500 ease-out"
                  style={{ width: `${max > 0 ? (folder.bytes / max) * 100 : 0}%`, backgroundColor: 'var(--color-accent)' }}
                />
              </div>
            </div>

            <div className="shrink-0 text-right">
              <div className="text-sm font-semibold tabular-nums">{formatBytes(folder.bytes)}</div>
              <div className="text-xs text-ink-muted tabular-nums">{formatNumber(folder.fileCount)} files</div>
            </div>
          </button>
        ))}
      </div>
    </section>
  );
}
