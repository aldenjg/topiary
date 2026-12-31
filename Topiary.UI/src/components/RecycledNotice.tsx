import { RefreshCw, Trash2 } from 'lucide-react';
import { useStore } from '../store';
import { baseName, formatCount } from '../utils';

/**
 * Stays up until the next scan, because the figures it qualifies do too. It never
 * says space was freed: moving a file to the bin frees none.
 */
export function RecycledNotice() {
  const recycled = useStore((s) => s.recycled);
  const currentPath = useStore((s) => s.currentPath);
  const startScan = useStore((s) => s.startScan);
  const openRecycleBin = useStore((s) => s.openRecycleBin);
  if (recycled.length === 0) return null;

  const what = recycled.length === 1 ? baseName(recycled[0]) : formatCount(recycled.length, 'item');

  return (
    <div
      role="status"
      className="flex flex-wrap items-center gap-x-4 gap-y-2.5 rounded-xl border border-hairline bg-surface px-4 py-3 text-sm"
    >
      <Trash2 className="h-4 w-4 shrink-0 text-ink-secondary" />
      <div className="min-w-0 flex-1 basis-72">
        <div className="break-words">Moved {what} to the Recycle Bin</div>
        <div className="mt-0.5 text-xs text-ink-muted">
          This frees no space until you empty the bin. Sizes and totals here are from before the move.
        </div>
      </div>
      <div className="flex shrink-0 gap-2">
        <button
          onClick={openRecycleBin}
          className="rounded-lg border border-hairline px-3 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised"
        >
          Open Recycle Bin
        </button>
        <button
          onClick={() => startScan(currentPath)}
          className="flex items-center gap-1.5 rounded-lg border border-hairline px-3 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised"
        >
          <RefreshCw className="h-3 w-3" />
          Scan again
        </button>
      </div>
    </div>
  );
}
