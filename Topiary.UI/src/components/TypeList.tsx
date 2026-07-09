import { useStore } from '../store';
import { CATEGORIES, categorize, formatBytes, formatNumber } from '../utils';

/**
 * Storage by file type — each extension carries its category's color so the
 * list cross-references the overview bar.
 */
export function TypeList() {
  const { byExtension, isScanning } = useStore();
  const types = byExtension.slice(0, 12);
  const max = types.length > 0 ? types[0].bytes : 0;

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface p-5">
      <h2 className="text-sm font-semibold">File types</h2>
      <p className="mt-0.5 text-xs text-ink-muted">What kinds of files use the space</p>

      <div className="mt-4 space-y-1">
        {types.length === 0 && isScanning &&
          Array.from({ length: 6 }, (_, i) => (
            <div key={i} className="animate-shimmer h-11 rounded-lg" style={{ animationDelay: `${i * 90}ms` }} />
          ))}

        {types.map((ext) => {
          const category = CATEGORIES.find((c) => c.id === categorize(ext.extension))!;
          return (
            <div key={ext.extension} className="flex items-center gap-3 rounded-lg px-2.5 py-2 transition-colors hover:bg-raised">
              <span className="h-2.5 w-2.5 shrink-0 rounded-full" style={{ backgroundColor: category.color }} title={category.label} />

              <div className="min-w-0 flex-1">
                <div className="flex items-baseline gap-2">
                  <span className="truncate font-mono text-sm font-medium">{ext.extension}</span>
                  <span className="shrink-0 text-xs text-ink-muted">{category.label}</span>
                </div>
                <div className="mt-1.5 h-[3px] w-full overflow-hidden rounded-full bg-raised">
                  <div
                    className="h-full rounded-full transition-[width] duration-500 ease-out"
                    style={{ width: `${max > 0 ? (ext.bytes / max) * 100 : 0}%`, backgroundColor: category.color }}
                  />
                </div>
              </div>

              <div className="shrink-0 text-right">
                <div className="text-sm font-semibold tabular-nums">{formatBytes(ext.bytes)}</div>
                <div className="text-xs text-ink-muted tabular-nums">{formatNumber(ext.fileCount)} files</div>
              </div>
            </div>
          );
        })}
      </div>
    </section>
  );
}
