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
    <div role="status" className="flex shrink-0 items-center gap-3 border-b border-hairline bg-surface px-3 py-1.5">
      <span className="min-w-0 flex-1">
        Moved {what} to the Recycle Bin.{' '}
        <span className="text-ink-muted">
          This frees no space until you empty the bin. Sizes and totals here are from before the move.
        </span>
      </span>
      <button onClick={openRecycleBin} className="btn">
        Open Recycle Bin
      </button>
      <button onClick={() => startScan(currentPath)} className="btn">
        Rescan
      </button>
    </div>
  );
}
