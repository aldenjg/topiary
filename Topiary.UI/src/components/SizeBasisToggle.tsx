import { useStore } from '../store';
import { SIZE_BASIS_HINT, SIZE_BASIS_LABEL } from '../utils';
import type { SizeBasis } from '../types';

const OPTIONS: SizeBasis[] = ['allocated', 'logical'];

/**
 * Switches every size in the app between the two things "size" can mean. The
 * choice is explicit rather than hidden because the two numbers differ by a lot
 * for exactly the files people are usually hunting: virtual disks, sparse files,
 * and OneDrive placeholders.
 */
export function SizeBasisToggle() {
  const sizeBasis = useStore((s) => s.sizeBasis);
  const setSizeBasis = useStore((s) => s.setSizeBasis);

  return (
    <div className="flex rounded-lg border border-hairline p-0.5" role="group" aria-label="Size basis">
      {OPTIONS.map((option) => {
        const active = sizeBasis === option;
        return (
          <button
            key={option}
            onClick={() => setSizeBasis(option)}
            title={SIZE_BASIS_HINT[option]}
            aria-pressed={active}
            className={`rounded-md px-2.5 py-1.5 text-xs transition-colors ${
              active ? 'bg-raised text-ink' : 'text-ink-muted hover:text-ink-secondary'
            }`}
          >
            {SIZE_BASIS_LABEL[option]}
          </button>
        );
      })}
    </div>
  );
}
