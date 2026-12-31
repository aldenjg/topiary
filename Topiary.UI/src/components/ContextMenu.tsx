import { useEffect, useLayoutEffect, useRef, useState } from 'react';

export interface MenuItem {
  label: string;
  shortcut?: string;
  disabled?: boolean;
  onClick: () => void;
}

/** A menu at a point in the window. `null` separates groups. */
export function ContextMenu({
  at,
  items,
  onClose,
}: {
  at: { x: number; y: number };
  items: (MenuItem | null)[];
  onClose: () => void;
}) {
  const menu = useRef<HTMLDivElement>(null);
  const [position, setPosition] = useState(at);

  useLayoutEffect(() => {
    const { width, height } = menu.current!.getBoundingClientRect();
    setPosition({
      x: Math.max(4, Math.min(at.x, window.innerWidth - width - 4)),
      y: Math.max(4, Math.min(at.y, window.innerHeight - height - 4)),
    });
  }, [at]);

  useEffect(() => {
    const opener = document.activeElement as HTMLElement | null;
    menu.current?.focus();
    const onPointer = (event: MouseEvent) => {
      if (!menu.current?.contains(event.target as Node)) onClose();
    };
    window.addEventListener('mousedown', onPointer, true);
    window.addEventListener('blur', onClose);
    window.addEventListener('resize', onClose);
    return () => {
      window.removeEventListener('mousedown', onPointer, true);
      window.removeEventListener('blur', onClose);
      window.removeEventListener('resize', onClose);
      opener?.focus();
    };
  }, [onClose]);

  const step = (direction: 1 | -1) => {
    const buttons = [...menu.current!.querySelectorAll<HTMLButtonElement>('button:not(:disabled)')];
    const current = buttons.indexOf(document.activeElement as HTMLButtonElement);
    const next = current < 0 ? (direction === 1 ? 0 : buttons.length - 1) : current + direction;
    buttons[(next + buttons.length) % buttons.length]?.focus();
  };

  return (
    <div
      ref={menu}
      role="menu"
      tabIndex={-1}
      onContextMenu={(event) => event.preventDefault()}
      onKeyDown={(event) => {
        if (event.key === 'ArrowDown') step(1);
        else if (event.key === 'ArrowUp') step(-1);
        else if (event.key === 'Escape' || event.key === 'Tab') onClose();
        else return;
        event.preventDefault();
      }}
      className="fixed z-40 min-w-56 border border-baseline bg-surface py-1 shadow-lg shadow-black/50 outline-none"
      style={{ left: position.x, top: position.y }}
    >
      {items.map((item, i) =>
        item === null ? (
          <div key={i} role="separator" className="my-1 h-px bg-hairline" />
        ) : (
          <button
            key={item.label}
            role="menuitem"
            disabled={item.disabled}
            onClick={() => {
              onClose();
              item.onClick();
            }}
            className="flex h-[26px] w-full items-center justify-between gap-8 px-3 text-left outline-none enabled:hover:bg-row-active enabled:focus:bg-row-active disabled:text-ink-muted/60"
          >
            {item.label}
            {item.shortcut && <span className="text-xs text-ink-muted">{item.shortcut}</span>}
          </button>
        ),
      )}
    </div>
  );
}
