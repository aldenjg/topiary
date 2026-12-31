import { useEffect, useRef } from 'react';
import { Loader2, ShieldAlert, Trash2, TriangleAlert } from 'lucide-react';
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
        className="animate-rise w-full max-w-lg rounded-xl border border-hairline bg-surface p-5 shadow-2xl"
      >
        <h2 id="recycle-title" className="flex items-center gap-2 text-sm font-semibold">
          {stopped ? (
            <ShieldAlert className="h-4 w-4 shrink-0 text-critical" />
          ) : (
            <Trash2 className="h-4 w-4 shrink-0 text-ink-secondary" />
          )}
          {title}
        </h2>

        <div id="recycle-body" className="mt-4 space-y-3 text-xs text-ink-secondary">
          <div className="rounded-lg border border-hairline bg-raised/50 px-3 py-2.5">
            <div className="break-words text-sm font-medium text-ink">{baseName(path)}</div>
            <div className="mt-0.5 break-all text-ink-muted">{path}</div>
            {phase === 'checking' ? (
              <div className="mt-2 flex items-center gap-1.5 text-ink-muted">
                <Loader2 className="h-3 w-3 animate-spin" />
                Measuring what is there now…
              </div>
            ) : (
              item && (
                <div className="mt-2 tabular-nums">
                  {formatBytes(item.allocatedBytes)} on disk
                  {item.isDirectory && ` · ${formatCount(item.fileCount, 'file')}`}
                </div>
              )
            )}
          </div>

          {stopped ? (
            <p>{message}</p>
          ) : (
            <p className="text-ink-muted">
              You can restore it from the Recycle Bin. It keeps taking up space until the bin is emptied.
            </p>
          )}

          {item?.warning && !stopped && (
            <p className="flex items-start gap-1.5">
              <TriangleAlert className="mt-0.5 h-3 w-3 shrink-0 text-critical" />
              {item.warning}
            </p>
          )}
        </div>

        <div className="mt-5 flex justify-end gap-2">
          <button
            ref={cancelButton}
            onClick={dismissRecycle}
            disabled={phase === 'moving'}
            className="rounded-lg border border-hairline px-4 py-2 text-xs text-ink-secondary transition-colors hover:bg-raised disabled:opacity-40"
          >
            {stopped ? 'Close' : 'Cancel'}
          </button>
          {!stopped && (
            <button
              onClick={confirmRecycle}
              disabled={phase !== 'confirm'}
              className="flex items-center gap-1.5 rounded-lg bg-critical px-4 py-2 text-xs font-medium text-white transition-opacity hover:opacity-90 disabled:opacity-40"
            >
              {phase === 'moving' && <Loader2 className="h-3 w-3 animate-spin" />}
              {phase === 'moving' ? 'Moving…' : 'Move to Recycle Bin'}
            </button>
          )}
        </div>
      </div>
    </div>
  );
}
