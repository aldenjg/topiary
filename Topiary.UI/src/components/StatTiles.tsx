import { useStore } from '../store';
import { formatDuration, formatNumber } from '../utils';

const compact = new Intl.NumberFormat('en', { notation: 'compact', maximumFractionDigits: 1 });

export function StatTiles() {
  const { progress, elapsedMs, hasResults } = useStore();

  const tiles = [
    { label: 'Files scanned', value: formatNumber(progress.filesScanned) },
    { label: 'Folders', value: formatNumber(progress.dirsScanned) },
    { label: 'Scan time', value: hasResults ? formatDuration(elapsedMs) : '—' },
    { label: 'Scan speed', value: progress.filesPerSec > 0 ? `${compact.format(progress.filesPerSec)}/s` : '—' },
  ];

  return (
    <div className="animate-rise grid grid-cols-2 gap-4 lg:grid-cols-4">
      {tiles.map((tile) => (
        <div key={tile.label} className="rounded-xl border border-hairline bg-surface px-5 py-4">
          <div className="text-xs text-ink-muted">{tile.label}</div>
          <div className="mt-1 text-2xl font-semibold tracking-tight">{tile.value}</div>
        </div>
      ))}
    </div>
  );
}
