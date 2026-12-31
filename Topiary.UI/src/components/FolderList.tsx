import { ChevronRight, FolderOpen } from 'lucide-react';
import { useStore } from '../store';
import { baseName, formatBytes, formatCount, sizeOf } from '../utils';
import { DeleteButton } from './DeleteButton';

/**
 * Largest folders (recursive sizes). Clicking a row drills into it rather than
 * jumping to Explorer: "open the folder in a file manager" does not answer the
 * question the user is asking, which is what inside it is big.
 */
export function FolderList() {
  const { topFolders, isScanning, sizeBasis, drillDown, openPath } = useStore();

  const folders = [...topFolders]
    .sort((a, b) => sizeOf(b, sizeBasis) - sizeOf(a, sizeBasis))
    .slice(0, 12);
  const max = folders.length > 0 ? sizeOf(folders[0], sizeBasis) : 0;

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface p-5">
      <h2 className="text-sm font-semibold">Largest folders</h2>
      <p className="mt-0.5 text-xs text-ink-muted">Sizes include everything inside — click to look inside</p>

      <div className="mt-4 space-y-1">
        {folders.length === 0 &&
          isScanning &&
          Array.from({ length: 6 }, (_, i) => (
            <div key={i} className="animate-shimmer h-11 rounded-lg" style={{ animationDelay: `${i * 90}ms` }} />
          ))}

        {folders.map((folder) => {
          const size = sizeOf(folder, sizeBasis);
          return (
            <div
              key={folder.path}
              className="group flex w-full items-center gap-3 rounded-lg px-2.5 py-2 transition-colors hover:bg-raised"
            >
              <button
                onClick={() => drillDown(folder.path)}
                title={`Look inside ${folder.path}`}
                className="flex min-w-0 flex-1 items-center gap-3 text-left"
              >
                <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-md bg-raised transition-colors group-hover:bg-baseline">
                  <FolderOpen className="h-4 w-4 text-ink-secondary" />
                </div>

                <div className="min-w-0 flex-1">
                  <div className="flex items-center gap-1.5">
                    <span className="truncate text-sm font-medium">{baseName(folder.path)}</span>
                    <ChevronRight className="h-3 w-3 shrink-0 text-ink-muted opacity-0 transition-opacity group-hover:opacity-100" />
                  </div>
                  <div className="truncate text-xs text-ink-muted">{folder.path}</div>
                  <div className="mt-1.5 h-[3px] w-full overflow-hidden rounded-full bg-raised">
                    <div
                      className="h-full rounded-full transition-[width] duration-500 ease-out"
                      style={{
                        width: `${max > 0 ? (size / max) * 100 : 0}%`,
                        backgroundColor: 'var(--color-accent)',
                      }}
                    />
                  </div>
                </div>
              </button>

              <div className="shrink-0 text-right">
                <div className="text-sm font-semibold tabular-nums">{formatBytes(size)}</div>
                <div className="text-xs text-ink-muted tabular-nums">{formatCount(folder.fileCount, 'file')}</div>
              </div>

              <div className="flex shrink-0">
                <button
                  onClick={() => openPath(folder.path)}
                  aria-label={`Show ${folder.path} in Explorer`}
                  title="Show in Explorer"
                  className="shrink-0 rounded-md p-1.5 text-ink-muted opacity-0 transition hover:text-ink focus-visible:opacity-100 group-hover:opacity-100"
                >
                  <FolderOpen className="h-3.5 w-3.5" />
                </button>
                <DeleteButton path={folder.path} />
              </div>
            </div>
          );
        })}
      </div>
    </section>
  );
}
