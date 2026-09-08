import { useStore } from '../store';
import { formatDuration, formatNumber } from '../utils';

export function StatTiles() {
  const { progress, elapsedMs, hasResults } = useStore();

  const tiles = [
    { label: 'Files scanned', value: formatNumber(progress.filesScanned) },
    { label: 'Folders', value: formatNumber(progress.dirsScanned) },
    { label: 'Scan time', value: hasResults ? formatDuration(elapsedMs) : '—' },
  ];

  return (
    <div className="animate-rise grid grid-cols-1 gap-4 sm:grid-cols-3">
      {tiles.map((tile) => (
        <div key={tile.label} className="rounded-xl border border-hairline bg-surface px-5 py-4">
          <div className="text-xs text-ink-muted">{tile.label}</div>
          <div className="mt-1 text-2xl font-semibold tracking-tight">{tile.value}</div>
        </div>
      ))}
    </div>
  );
}
