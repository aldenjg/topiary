import { useRef, useState } from 'react';
import type { ReactNode } from 'react';

const MIN_PANE = 90;
const clamp = (share: number) => Math.min(0.85, Math.max(0.15, share));

/** Two panes, one above the other, with a bar between them to drag. Remembers its place. */
export function SplitPane({ top, bottom, storageKey }: { top: ReactNode; bottom: ReactNode | null; storageKey: string }) {
  const box = useRef<HTMLDivElement>(null);
  const [share, setShare] = useState(() => clamp(Number(localStorage.getItem(storageKey)) || 0.42));

  const resize = (next: number) => {
    setShare(clamp(next));
    localStorage.setItem(storageKey, String(clamp(next)));
  };

  return (
    <div ref={box} className="flex h-full flex-col">
      <div className="min-h-0 flex-1" style={{ minHeight: MIN_PANE }}>
        {top}
      </div>
      {bottom && (
        <>
          <div
            role="separator"
            aria-orientation="horizontal"
            aria-label="Resize the treemap"
            aria-valuenow={Math.round(share * 100)}
            aria-valuemin={15}
            aria-valuemax={85}
            tabIndex={0}
            onMouseDown={(event) => event.preventDefault()} // dragging leaves the focus where it was
            onPointerDown={(event) => event.currentTarget.setPointerCapture(event.pointerId)}
            onPointerMove={(event) => {
              if (!event.currentTarget.hasPointerCapture(event.pointerId)) return;
              const { bottom: edge, height } = box.current!.getBoundingClientRect();
              resize((edge - event.clientY) / height);
            }}
            onKeyDown={(event) => {
              if (event.key === 'ArrowUp') resize(share + 0.03);
              else if (event.key === 'ArrowDown') resize(share - 0.03);
              else return;
              event.preventDefault();
            }}
            className="h-[5px] shrink-0 cursor-row-resize touch-none border-y border-hairline bg-surface hover:bg-accent focus-visible:bg-accent active:bg-accent"
          />
          <div className="shrink-0" style={{ height: `${share * 100}%`, minHeight: MIN_PANE }}>
            {bottom}
          </div>
        </>
      )}
    </div>
  );
}
