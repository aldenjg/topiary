import { File, Folder } from 'lucide-react';
import { cn, formatShare } from '../utils';

/** A percentage and the same fraction as a bar, close enough to read as one thing. */
export function ShareCell({ share, color = 'var(--color-share)' }: { share: number | null; color?: string }) {
  return (
    <>
      <span className={cn('w-12 shrink-0 text-right tabular-nums', share === null && 'text-ink-muted')}>
        {share === null ? '—' : formatShare(share)}
      </span>
      <span className="ml-2.5 h-2.5 flex-1 bg-white/5" aria-hidden>
        <span className="block h-full" style={{ width: `${(share ?? 0) * 100}%`, backgroundColor: color }} />
      </span>
    </>
  );
}

export function FolderIcon() {
  return <Folder aria-hidden className="h-[15px] w-[15px] shrink-0 fill-folder text-folder" />;
}

export function FileIcon() {
  return <File aria-hidden className="h-[15px] w-[15px] shrink-0 text-ink-muted" strokeWidth={1.5} />;
}
