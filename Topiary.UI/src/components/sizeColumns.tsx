import type { ReactNode } from 'react';
import { nextSort } from '../tree';
import type { Sort } from '../tree';
import type { SizeBasis } from '../types';
import { SIZE_BASIS_HINT, SIZE_BASIS_LABEL } from '../utils';
import type { Column } from './DataTable';

/**
 * Both sizes side by side. The one the table is sorted by is also the one the
 * percentages use, so choosing a size basis is just choosing a column.
 */
export function sizeColumns<Row>({
  sort,
  setSort,
  sizeBasis,
  setSizeBasis,
  render,
}: {
  sort: Sort;
  setSort: (sort: Sort) => void;
  sizeBasis: SizeBasis;
  setSizeBasis: (basis: SizeBasis) => void;
  render: (row: Row, basis: SizeBasis) => ReactNode;
}): Column<Row>[] {
  return (['allocated', 'logical'] as const).map((basis) => ({
    id: basis,
    label: SIZE_BASIS_LABEL[basis],
    title: SIZE_BASIS_HINT[basis],
    width: '110px',
    numeric: true,
    sort: {
      active: sort.by === 'size' && sizeBasis === basis,
      descending: sort.descending,
      onClick: () => {
        if (sizeBasis === basis) return setSort(nextSort(sort, 'size'));
        setSizeBasis(basis);
        setSort({ by: 'size', descending: true });
      },
    },
    render: (row) => (
      <span className={sizeBasis === basis ? 'text-ink' : 'text-ink-muted'}>{render(row, basis)}</span>
    ),
  }));
}
