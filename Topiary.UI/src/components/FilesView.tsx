import { useMemo, useState } from 'react';
import { useStore } from '../store';
import { compareBy, nextSort } from '../tree';
import type { Sort } from '../tree';
import type { FileStat } from '../types';
import { baseName, folderAbove, formatBytes, formatCount, pathKey, sizeOf } from '../utils';
import { ContextMenu } from './ContextMenu';
import { DataTable } from './DataTable';
import { FileIcon } from './cells';
import { handleActionKey, menuFor } from './rowActions';
import { sizeColumns } from './sizeColumns';

interface FileRow extends FileStat {
  key: string;
  name: string;
  folder: string;
  fileCount: number;
}

/** The biggest individual files, wherever they are. */
export function FilesView() {
  const largestFiles = useStore((s) => s.largestFiles);
  const isScanning = useStore((s) => s.isScanning);
  const sizeBasis = useStore((s) => s.sizeBasis);
  const setSizeBasis = useStore((s) => s.setSizeBasis);
  const selected = useStore((s) => s.selection.files);
  const select = useStore((s) => s.select);
  const openPath = useStore((s) => s.openPath);

  const [sort, setSort] = useState<Sort>({ by: 'size', descending: true });
  const [filter, setFilter] = useState('');
  const [menu, setMenu] = useState<{ row: FileRow; at: { x: number; y: number } } | null>(null);

  const rows = useMemo(() => {
    const wanted = filter.trim().toLowerCase();
    return largestFiles
      .filter((f) => f.path.toLowerCase().includes(wanted))
      .map((f): FileRow => ({
        ...f,
        key: pathKey(f.path),
        name: baseName(f.path),
        folder: folderAbove(f.path),
        fileCount: 1,
      }))
      .sort(compareBy(sort, sizeBasis));
  }, [largestFiles, filter, sort, sizeBasis]);

  return (
    <div className="flex h-full flex-col">
      <div className="flex h-9 shrink-0 items-center gap-3 px-2">
        <input
          type="text"
          value={filter}
          onChange={(e) => {
            setFilter(e.target.value);
            select('files', null); // the filter may hide it, and actions apply to what is selected
          }}
          placeholder="Filter by name or folder"
          aria-label="Filter the largest files"
          spellCheck={false}
          className="field w-72"
        />
        <span className="text-xs text-ink-muted">
          {filter.trim()
            ? `${formatCount(rows.length, 'match', 'matches')} among the ${formatCount(largestFiles.length, 'largest file')}, ` +
              formatBytes(rows.reduce((sum, f) => sum + sizeOf(f, sizeBasis), 0))
            : `The ${formatCount(largestFiles.length, 'largest file')} in this scan`}
        </span>
      </div>
      <div className="min-h-0 flex-1 border-t border-hairline">
        <DataTable
          label="Largest files"
          rows={rows}
          selected={selected === null ? null : pathKey(selected)}
          onSelect={(row) => select('files', row.path)}
          onActivate={(row) => openPath(row.path)}
          onMenu={(row, at) => setMenu({ row, at })}
          onKey={(event, row) => handleActionKey(event, row.path)}
          empty={filter.trim() ? 'No file here matches the filter.' : isScanning ? 'Scanning…' : 'This scan found no files.'}
          columns={[
            {
              id: 'name',
              label: 'Name',
              width: 'minmax(160px, 2fr)',
              sort: {
                active: sort.by === 'name',
                descending: sort.descending,
                onClick: () => setSort(nextSort(sort, 'name')),
              },
              render: (row) => (
                <>
                  <FileIcon />
                  <span className="truncate whitespace-pre pl-1.5" title={row.path}>
                    {row.name}
                  </span>
                </>
              ),
            },
            {
              id: 'folder',
              label: 'Folder',
              width: 'minmax(160px, 3fr)',
              render: (row) => (
                <span className="truncate text-ink-muted" title={row.folder}>
                  {row.folder}
                </span>
              ),
            },
            ...sizeColumns<FileRow>({
              sort,
              setSort,
              sizeBasis,
              setSizeBasis,
              render: (row, basis) => formatBytes(sizeOf(row, basis)),
            }),
          ]}
        />
      </div>
      {menu && <ContextMenu at={menu.at} items={menuFor(menu.row.path, 'file')} onClose={() => setMenu(null)} />}
    </div>
  );
}
