import { Trash2 } from 'lucide-react';
import { useStore } from '../store';

/**
 * Opens the confirmation for one item; deletes nothing itself. Hidden until the
 * row is hovered or the button is focused, and absent while a scan is running,
 * when the lists are still moving under the pointer.
 */
export function DeleteButton({ path }: { path: string }) {
  const ready = useStore((s) => s.hasResults && !s.isScanning);
  const requestRecycle = useStore((s) => s.requestRecycle);
  if (!ready) return null;

  return (
    <button
      onClick={() => requestRecycle(path)}
      aria-label={`Move ${path} to the Recycle Bin`}
      title="Move to Recycle Bin"
      className="shrink-0 rounded-md p-1.5 text-ink-muted opacity-0 transition hover:text-critical focus-visible:opacity-100 group-hover:opacity-100"
    >
      <Trash2 className="h-3.5 w-3.5" />
    </button>
  );
}
