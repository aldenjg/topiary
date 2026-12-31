import { useState } from 'react';
import { useStore } from '../store';
import type { DriveInfo } from '../types';
import { formatBytes } from '../utils';
import { DataTable } from './DataTable';
import type { Column } from './DataTable';
import { ShareCell } from './cells';

type DriveRow = DriveInfo & { key: string };

const used = (drive: DriveInfo) => drive.totalBytes - drive.freeBytes;

/** Before the first scan: the drives, in the same table everything else uses. */
export function DrivesView({ onTarget }: { onTarget: (path: string) => void }) {
  const drives = useStore((s) => s.drives);
  const startScan = useStore((s) => s.startScan);
  const [selected, setSelected] = useState<string | null>(null);

  const size = (id: string, label: string, value: (drive: DriveInfo) => number): Column<DriveRow> => ({
    id,
    label,
    width: '110px',
    numeric: true,
    render: (row) => formatBytes(value(row)),
  });

  return (
    <div className="flex h-full flex-col">
      <p className="shrink-0 px-3 py-2.5 text-ink-secondary">
        Double-click a drive to scan it, or type a folder above.
      </p>
      <div className="min-h-0 flex-1 border-t border-hairline">
        <DataTable
          label="Drives"
          rows={drives.map((d) => ({ ...d, key: d.root }))}
          selected={selected}
          onSelect={(row) => {
            setSelected(row.key);
            onTarget(row.root);
          }}
          onActivate={(row) => startScan(row.root)}
          empty="No fixed drives found. Type a folder above to scan it."
          columns={[
            {
              id: 'name',
              label: 'Drive',
              width: 'minmax(180px, 1fr)',
              render: (row) => (
                <span className="truncate">
                  {row.label || 'Local Disk'} ({row.root.slice(0, 2)})
                </span>
              ),
            },
            {
              id: 'share',
              label: '% used',
              width: 'minmax(130px, 1fr)',
              render: (row) => {
                const share = row.totalBytes > 0 ? used(row) / row.totalBytes : 0;
                return <ShareCell share={share} color={share > 0.9 ? '#9c3f3c' : undefined} />;
              },
            },
            size('used', 'Used', used),
            size('free', 'Free', (d) => d.freeBytes),
            size('total', 'Capacity', (d) => d.totalBytes),
            { id: 'format', label: 'Format', width: '80px', render: (row) => row.format },
          ]}
        />
      </div>
    </div>
  );
}
