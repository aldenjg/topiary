import { useMemo, useState } from 'react';
import { useStore } from '../store';
import { compareBy, nextSort } from '../tree';
import type { Sort } from '../tree';
import type { ExtStat } from '../types';
import { CATEGORIES, buildCategorySlices, categorize, formatBytes, formatNumber, formatShare, sizeOf } from '../utils';
import type { Category } from '../utils';
import { DataTable } from './DataTable';
import { ShareCell } from './cells';
import { sizeColumns } from './sizeColumns';

interface TypeRow extends ExtStat {
  key: string;
  name: string;
  category: Category;
  share: number;
}

/** What kinds of file the space went to, by category and then by extension. */
export function TypesView() {
  const byExtension = useStore((s) => s.byExtension);
  const progress = useStore((s) => s.progress);
  const isScanning = useStore((s) => s.isScanning);
  const sizeBasis = useStore((s) => s.sizeBasis);
  const setSizeBasis = useStore((s) => s.setSizeBasis);
  const [sort, setSort] = useState<Sort>({ by: 'size', descending: true });
  const [selected, setSelected] = useState<string | null>(null);

  const total = sizeBasis === 'allocated' ? progress.allocatedBytesTotal : progress.bytesTotal;
  const slices = buildCategorySlices(byExtension, total, sizeBasis);
  const rows = useMemo(
    () =>
      byExtension
        .map((ext): TypeRow => ({
          ...ext,
          key: ext.extension,
          name: ext.extension,
          category: CATEGORIES.find((c) => c.id === categorize(ext.extension))!,
          share: total > 0 ? Math.min(1, sizeOf(ext, sizeBasis) / total) : 0,
        }))
        .sort(compareBy(sort, sizeBasis)),
    [byExtension, sort, sizeBasis, total],
  );

  return (
    <div className="flex h-full flex-col">
      {slices.length > 0 && total > 0 && (
        <div className="shrink-0 px-3 py-2.5">
          <div className="flex h-3.5 w-full gap-px">
            {slices.map((slice) => (
              <div
                key={slice.id}
                style={{ width: `${(slice.bytes / total) * 100}%`, backgroundColor: slice.color }}
                title={`${slice.label}: ${formatBytes(slice.bytes)}`}
              />
            ))}
          </div>
          <div className="mt-2 flex flex-wrap gap-x-5 gap-y-0.5 text-xs">
            {slices.map((slice) => (
              <span key={slice.id} className="flex items-center gap-1.5 tabular-nums">
                <Swatch color={slice.color} />
                {slice.label}
                <span className="text-ink-muted">
                  {formatBytes(slice.bytes)}, {formatShare(slice.bytes / total)}
                </span>
              </span>
            ))}
          </div>
        </div>
      )}
      <div className="min-h-0 flex-1 border-t border-hairline">
        <DataTable
          label="File types"
          rows={rows}
          selected={selected}
          onSelect={(row) => setSelected(row.key)}
          empty={isScanning ? 'Scanning…' : 'This scan found no files.'}
          columns={[
            {
              id: 'name',
              label: 'Extension',
              width: 'minmax(120px, 1fr)',
              sort: {
                active: sort.by === 'name',
                descending: sort.descending,
                onClick: () => setSort(nextSort(sort, 'name')),
              },
              render: (row) => <span className="truncate">{row.name}</span>,
            },
            {
              id: 'category',
              label: 'Category',
              width: '150px',
              render: (row) => (
                <span className="flex items-center gap-1.5 text-ink-secondary">
                  <Swatch color={row.category.color} />
                  {row.category.label}
                </span>
              ),
            },
            {
              id: 'share',
              label: '% of files scanned',
              title: 'Share of the total size of every file in this scan',
              width: 'minmax(130px, 3fr)',
              render: (row) => <ShareCell share={row.share} />,
            },
            ...sizeColumns<TypeRow>({
              sort,
              setSort,
              sizeBasis,
              setSizeBasis,
              render: (row, basis) => formatBytes(sizeOf(row, basis)),
            }),
            {
              id: 'files',
              label: 'Files',
              width: '96px',
              numeric: true,
              sort: {
                active: sort.by === 'files',
                descending: sort.descending,
                onClick: () => setSort(nextSort(sort, 'files')),
              },
              render: (row) => <span className="text-ink-secondary">{formatNumber(row.fileCount)}</span>,
            },
          ]}
        />
      </div>
    </div>
  );
}

function Swatch({ color }: { color: string }) {
  return <span className="h-2.5 w-2.5 shrink-0" style={{ backgroundColor: color }} />;
}
