import { useEffect, useMemo, useRef, useState } from 'react';
import { ChevronRight } from 'lucide-react';
import { useShallow } from 'zustand/react/shallow';
import { useStore } from '../store';
import { buildTreeRows, nextSort } from '../tree';
import type { Sort, TreeRow } from '../tree';
import { cn, formatBytes, formatNumber, folderAbove, pathKey } from '../utils';
import { ContextMenu } from './ContextMenu';
import { DataTable } from './DataTable';
import type { Column, DataTableHandle } from './DataTable';
import { SplitPane } from './SplitPane';
import { Treemap } from './Treemap';
import { FileIcon, FolderIcon, ShareCell } from './cells';
import { handleActionKey, menuFor } from './rowActions';
import { sizeColumns } from './sizeColumns';

const GAP_HINT =
  'Space Windows counts as used that belongs to no file in this scan: filesystem structures, ' +
  'System Restore copies, and anything the scan could not read.';

const isEntry = (row: TreeRow) => row.kind === 'folder' || row.kind === 'file';

/**
 * The scan as one tree: every folder opens in place, with its share of its parent.
 * The treemap below draws the same thing to scale, and the two share a selection.
 */
export function FoldersView() {
  const source = useStore(
    useShallow((s) => ({
      currentPath: s.currentPath,
      drives: s.drives,
      progress: s.progress,
      tree: s.tree,
      expanded: s.expanded,
      topFolders: s.topFolders,
      isScanning: s.isScanning,
      sizeBasis: s.sizeBasis,
    })),
  );
  const { isScanning, sizeBasis } = source;
  const selected = useStore((s) => s.selection.folders);
  const select = useStore((s) => s.select);
  const toggleFolder = useStore((s) => s.toggleFolder);
  const openPath = useStore((s) => s.openPath);
  const setSizeBasis = useStore((s) => s.setSizeBasis);
  const revealInTree = useStore((s) => s.revealInTree);
  const isTreemapShown = useStore((s) => s.isTreemapShown);

  const [sort, setSort] = useState<Sort>({ by: 'size', descending: true });
  const [menu, setMenu] = useState<{ path: string; kind: 'folder' | 'file'; at: { x: number; y: number } } | null>(null);
  const table = useRef<DataTableHandle>(null);

  const rows = useMemo(() => buildTreeRows(source, sort), [source, sort]);

  // Arrow keys work as soon as there is something to move through, unless the
  // user has already put the focus somewhere else.
  const isReady = useStore((s) => s.hasResults);
  useEffect(() => {
    if (isReady && document.activeElement === document.body) table.current?.focus();
  }, [isReady]);

  const columns: Column<TreeRow>[] = [
    {
      id: 'name',
      label: 'Name',
      width: 'minmax(220px, 4fr)',
      sort: { active: sort.by === 'name', descending: sort.descending, onClick: () => setSort(nextSort(sort, 'name')) },
      render: (row) => <NameCell row={row} canOpen={!isScanning} onToggle={() => toggleFolder(row.path)} />,
    },
    {
      id: 'share',
      label: '% of parent',
      width: 'minmax(130px, 3fr)',
      render: (row) => row.kind !== 'note' && <ShareCell share={row.share} />,
    },
    ...sizeColumns<TreeRow>({
      sort,
      setSort,
      sizeBasis,
      setSizeBasis,
      render: (row, basis) => {
        if (row.kind === 'note') return null;
        if (!row.measured) return <span className="text-ink-muted">not scanned</span>;
        if (row.kind === 'gap' && basis === 'logical') return null;
        return formatBytes(basis === 'allocated' ? row.allocatedBytes : row.bytes);
      },
    }),
    {
      id: 'files',
      label: 'Files',
      width: '96px',
      numeric: true,
      sort: { active: sort.by === 'files', descending: sort.descending, onClick: () => setSort(nextSort(sort, 'files')) },
      render: (row) =>
        row.kind === 'folder' &&
        row.measured && <span className="text-ink-secondary">{formatNumber(row.fileCount)}</span>,
    },
  ];

  const open = (path: string, kind: 'folder' | 'file') => (kind === 'folder' ? toggleFolder(path) : openPath(path));
  const kindOf = (row: TreeRow) => (row.kind === 'folder' ? 'folder' : 'file');

  const folders = (
    <DataTable
      ref={table}
      label="Folders"
      columns={columns}
      rows={rows}
      selected={selected === null ? null : pathKey(selected)}
      isSelectable={isEntry}
      onSelect={(row) => select('folders', row.path)}
      onActivate={(row) => open(row.path, kindOf(row))}
      onMenu={(row, at) => setMenu({ path: row.path, kind: kindOf(row), at })}
      onKey={(event, row) => {
        if (event.key === 'ArrowRight' && row.kind === 'folder') {
          if (!row.expanded) toggleFolder(row.path, true);
          else {
            const next = rows[rows.indexOf(row) + 1];
            if (next && next.depth > row.depth && isEntry(next)) select('folders', next.path);
          }
          return true;
        }
        if (event.key === 'ArrowLeft') {
          if (row.expanded) toggleFolder(row.path, false);
          else if (row.depth > 0) select('folders', folderAbove(row.path));
          return true;
        }
        return handleActionKey(event, row.path);
      }}
      tree={(row) => ({ level: row.depth + 1, expanded: row.kind === 'folder' ? row.expanded : undefined })}
    />
  );

  const treemap = isTreemapShown && (
    <Treemap
      onSelect={(path) => {
        revealInTree(path);
        table.current?.focus(); // so arrow keys and Delete carry on from here
      }}
      onOpen={open}
      onMenu={(path, kind, at) => {
        revealInTree(path);
        table.current?.focus();
        setMenu({ path, kind, at });
      }}
    />
  );

  return (
    <>
      <SplitPane top={folders} bottom={treemap || null} storageKey="treemap-share" />
      {menu && (
        <ContextMenu
          at={menu.at}
          items={menuFor(menu.path, menu.kind)}
          onClose={() => setMenu(null)}
        />
      )}
    </>
  );
}

function NameCell({ row, canOpen, onToggle }: { row: TreeRow; canOpen: boolean; onToggle: () => void }) {
  const isFolder = row.kind === 'folder';
  return (
    <div className="flex min-w-0 items-center" style={{ paddingLeft: row.depth * 16 }}>
      <span className="flex h-6 w-5 shrink-0 items-center justify-center">
        {isFolder && canOpen && (
          <button
            tabIndex={-1}
            aria-label={`${row.expanded ? 'Close' : 'Open'} ${row.name}`}
            onClick={onToggle}
            onDoubleClick={(event) => event.stopPropagation()}
            className="flex h-6 w-5 items-center justify-center text-ink-muted hover:text-ink"
          >
            <ChevronRight className={cn('h-3.5 w-3.5', row.expanded && 'rotate-90')} />
          </button>
        )}
      </span>
      {isFolder ? <FolderIcon /> : row.kind === 'file' ? <FileIcon /> : <span className="w-[15px] shrink-0" />}
      <span
        title={row.kind === 'gap' ? GAP_HINT : row.path || undefined}
        className={cn('truncate whitespace-pre pl-1.5', !isEntry(row) && 'text-ink-muted')}
      >
        {row.name}
      </span>
    </div>
  );
}
