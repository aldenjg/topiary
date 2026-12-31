import { useEffect, useId, useImperativeHandle, useRef } from 'react';
import type { KeyboardEvent, ReactNode, Ref } from 'react';
import { Virtuoso } from 'react-virtuoso';
import type { VirtuosoHandle } from 'react-virtuoso';
import { cn } from '../utils';

const ROW_HEIGHT = 24;

export interface Column<Row> {
  id: string;
  label: string;
  /** A CSS grid track. */
  width: string;
  numeric?: boolean;
  title?: string;
  /** Set when this column can order the table. */
  sort?: { active: boolean; descending: boolean; onClick: () => void };
  render: (row: Row) => ReactNode;
}

interface TreePosition {
  level: number;
  expanded?: boolean;
}

export interface DataTableHandle {
  focus: () => void;
}

/**
 * One list, used by every view: fixed columns, compact rows, a selection moved by
 * mouse or keyboard. Only the rows on screen are rendered.
 */
export function DataTable<Row extends { key: string }>({
  label,
  columns,
  rows,
  selected,
  onSelect,
  onActivate,
  onMenu,
  onKey,
  isSelectable = () => true,
  tree,
  empty,
  ref,
}: {
  label: string;
  columns: Column<Row>[];
  rows: Row[];
  /** Key of the selected row. It may name a row that is not in the list. */
  selected: string | null;
  onSelect: (row: Row) => void;
  /** Enter or double click. */
  onActivate?: (row: Row) => void;
  /** Right click, or the menu key, at a point in the window. */
  onMenu?: (row: Row, at: { x: number; y: number }) => void;
  /** Keys the table does not use itself. Return true when handled. */
  onKey?: (event: KeyboardEvent, row: Row) => boolean;
  isSelectable?: (row: Row) => boolean;
  tree?: (row: Row) => TreePosition;
  empty?: ReactNode;
  ref?: Ref<DataTableHandle>;
}) {
  const id = useId();
  const container = useRef<HTMLDivElement>(null);
  const list = useRef<VirtuosoHandle>(null);
  const template = columns.map((c) => c.width).join(' ');
  const index = selected === null ? -1 : rows.findIndex((r) => r.key === selected);

  useImperativeHandle(ref, () => ({ focus: () => container.current?.focus() }), []);

  // Follows the selection, not the row's index: re-sorting should not move the view.
  const latestIndex = useRef(index);
  useEffect(() => {
    latestIndex.current = index;
  });
  const isListed = index >= 0;
  useEffect(() => {
    if (isListed) list.current?.scrollIntoView({ index: latestIndex.current });
  }, [selected, isListed]);

  const move = (from: number, step: 1 | -1) => {
    for (let i = from; i >= 0 && i < rows.length; i += step) {
      if (isSelectable(rows[i])) return onSelect(rows[i]);
    }
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (rows.length === 0) return;
    const page = Math.max(1, Math.floor((container.current?.clientHeight ?? 0) / ROW_HEIGHT) - 2);
    const last = rows.length - 1;

    switch (event.key) {
      case 'ArrowDown':
        move(index + 1, 1);
        break;
      case 'ArrowUp':
        move(index < 0 ? last : index - 1, -1);
        break;
      case 'PageDown':
        move(Math.min(last, index + page), -1);
        break;
      case 'PageUp':
        move(Math.max(0, index - page), 1);
        break;
      case 'Home':
        move(0, 1);
        break;
      case 'End':
        move(last, -1);
        break;
      case 'Enter':
        if (index >= 0) onActivate?.(rows[index]);
        break;
      default:
        if (index < 0 || !onKey?.(event, rows[index])) return;
    }
    event.preventDefault();
  };

  return (
    <div className="flex h-full flex-col">
      <div
        className="grid h-[26px] shrink-0 overflow-hidden border-b border-hairline bg-surface text-xs text-ink-secondary [scrollbar-gutter:stable]"
        style={{ gridTemplateColumns: template }}
      >
        {columns.map((column) => {
          const { sort } = column;
          const className = cn(
            'flex min-w-0 items-center gap-1 border-r border-hairline px-2 last:border-r-0',
            column.numeric && 'justify-end',
          );
          if (!sort)
            return (
              <div key={column.id} className={className} title={column.title}>
                <span className="truncate">{column.label}</span>
              </div>
            );
          return (
            <button
              key={column.id}
              onClick={sort.onClick}
              title={column.title}
              aria-label={`Sort by ${column.label}`}
              aria-pressed={sort.active}
              className={cn(className, '-outline-offset-1 hover:bg-raised hover:text-ink', sort.active && 'text-ink')}
            >
              <span className="truncate">{column.label}</span>
              {sort.active && <SortArrow descending={sort.descending} />}
            </button>
          );
        })}
      </div>

      <div
        ref={container}
        role={tree ? 'treegrid' : 'grid'}
        aria-label={label}
        aria-rowcount={rows.length}
        aria-activedescendant={index >= 0 ? `${id}-${index}` : undefined}
        tabIndex={0}
        onKeyDown={onKeyDown}
        onContextMenu={(event) => {
          event.preventDefault();
          // The menu key has no pointer position worth using: open at the row.
          if (event.button === 2 || index < 0) return;
          const row = document.getElementById(`${id}-${index}`)?.getBoundingClientRect();
          if (row) onMenu?.(rows[index], { x: row.left + 40, y: row.bottom });
        }}
        className="group/table min-h-0 flex-1 outline-none"
      >
        {rows.length === 0 ? (
          <div className="px-3 py-2 text-ink-muted">{empty}</div>
        ) : (
          <Virtuoso
            ref={list}
            data={rows}
            fixedItemHeight={ROW_HEIGHT}
            tabIndex={-1}
            computeItemKey={(_, row) => row.key}
            className="[scrollbar-gutter:stable]"
            style={{ height: '100%', overflowX: 'hidden' }}
            itemContent={(i, row) => {
              const isSelected = i === index;
              const position = tree?.(row);
              return (
                <div
                  id={`${id}-${i}`}
                  role="row"
                  aria-rowindex={i + 1}
                  aria-selected={isSelected}
                  aria-level={position?.level}
                  aria-expanded={position?.expanded}
                  onMouseDown={(event) => {
                    // The focus belongs to the table, not to whatever was clicked in it.
                    event.preventDefault();
                    container.current?.focus({ preventScroll: true });
                    if (isSelectable(row)) onSelect(row);
                  }}
                  onDoubleClick={() => isSelectable(row) && onActivate?.(row)}
                  onContextMenu={(event) => {
                    if (event.button === 2 && isSelectable(row))
                      onMenu?.(row, { x: event.clientX, y: event.clientY });
                  }}
                  className={cn(
                    'grid h-6 cursor-default',
                    isSelected
                      ? 'bg-row-selected group-focus/table:bg-row-active'
                      : isSelectable(row) && 'hover:bg-row-hover',
                  )}
                  style={{ gridTemplateColumns: template }}
                >
                  {columns.map((column) => (
                    <div
                      key={column.id}
                      role="gridcell"
                      className={cn(
                        'flex min-w-0 items-center px-2',
                        column.numeric && 'justify-end whitespace-nowrap tabular-nums',
                      )}
                    >
                      {column.render(row)}
                    </div>
                  ))}
                </div>
              );
            }}
          />
        )}
      </div>
    </div>
  );
}

function SortArrow({ descending }: { descending: boolean }) {
  return (
    <svg viewBox="0 0 8 5" className={cn('h-[5px] w-2 shrink-0 fill-current', !descending && 'rotate-180')} aria-hidden>
      <path d="M0 0h8L4 5z" />
    </svg>
  );
}
