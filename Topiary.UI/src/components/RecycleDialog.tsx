import { useEffect, useRef } from 'react';
import { useStore } from '../store';
import { baseName, formatBytes, formatCount } from '../utils';

/**
 * The one place a deletion is agreed to. The figures are measured when the dialog
 * opens rather than copied from the scan, and Cancel holds the focus, so pressing
 * Enter out of habit deletes nothing.
 */
export function RecycleDialog() {
  const recycle = useStore((s) => s.recycle);
  const confirmRecycle = useStore((s) => s.confirmRecycle);
  const dismissRecycle = useStore((s) => s.dismissRecycle);
  const cancelButton = useRef<HTMLButtonElement>(null);

  const open = recycle !== null;
  const phase = recycle?.phase;

  useEffect(() => {
    if (!open) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') dismissRecycle();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, dismissRecycle]);

  // Back to the list afterwards, so the arrow keys carry on where they were.
  useEffect(() => {
    if (!open) return;
    const opener = document.activeElement as HTMLElement | null;
    return () => opener?.focus();
  }, [open]);

  useEffect(() => {
    if (open) cancelButton.current?.focus();
  }, [open, phase]);

  if (!recycle) return null;

  const { path, item, message } = recycle;
  const stopped = phase === 'refused' || phase === 'failed';
  const title =
    phase === 'refused'
      ? "Topiary won't delete this"
      : phase === 'failed'
        ? 'This was not moved to the Recycle Bin'
        : 'Move this to the Recycle Bin?';

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center overflow-y-auto bg-black/60 p-6 pt-28"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) dismissRecycle();
      }}
    >
      <div
        role="alertdialog"
        aria-modal="true"
        aria-labelledby="recycle-title"
        aria-describedby="recycle-body"
        className="w-full max-w-lg rounded border border-baseline bg-surface shadow-xl shadow-black/50"
      >
        <div className="p-5">
          <h2 id="recycle-title" className="text-[15px] font-semibold">
            {title}
          </h2>

          <div id="recycle-body" className="mt-3 space-y-3">
            <div className="selectable border border-hairline bg-plane px-3 py-2">
              <div className="break-words">{baseName(path)}</div>
              <div className="mt-0.5 break-all text-xs text-ink-muted">{path}</div>
              {phase === 'checking' ? (
                <div className="mt-1.5 text-ink-muted">Measuring what is there now…</div>
              ) : (
                item && (
                  <div className="mt-1.5 tabular-nums">
                    {formatBytes(item.allocatedBytes)} on disk
                    {item.isDirectory && `, ${formatCount(item.fileCount, 'file')}`}
                  </div>
                )
              )}
            </div>

            {stopped ? (
              <p>{message}</p>
            ) : (
              <p className="text-ink-secondary">
                You can restore it from the Recycle Bin. It keeps taking up space until the bin is emptied.
              </p>
            )}

            {item?.warning && !stopped && <p className="border-l-2 border-critical pl-2.5">{item.warning}</p>}
          </div>
        </div>

        <div className="flex justify-end gap-2 border-t border-hairline px-5 py-3">
          <button ref={cancelButton} onClick={dismissRecycle} disabled={phase === 'moving'} className="btn min-w-20">
            {stopped ? 'Close' : 'Cancel'}
          </button>
          {!stopped && (
            <button onClick={confirmRecycle} disabled={phase !== 'confirm'} className="btn btn-danger">
              {phase === 'moving' ? 'Moving…' : 'Move to Recycle Bin'}
            </button>
          )}
        </div>
      </div>
    </div>
  );
}
