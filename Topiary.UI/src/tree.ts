import type { DirectoryView, DriveInfo, ScanState, SizeBasis } from './types';
import { formatCount, isDriveRoot, pathKey, sizeOf } from './utils';

/** Which column a table is ordered by. "size" means whichever size basis is active. */
export interface Sort {
  by: 'name' | 'size' | 'files';
  descending: boolean;
}

export interface TreeRow {
  /** `gap` is used space no file explains; `note` is a line of text, not an entry. */
  kind: 'folder' | 'file' | 'gap' | 'note';
  key: string;
  path: string;
  name: string;
  depth: number;
  bytes: number;
  allocatedBytes: number;
  fileCount: number;
  /** False for a folder the scan never reached. Its size is unknown, not zero. */
  measured: boolean;
  expanded: boolean;
  /** Fraction of the parent on the active size basis; null when it cannot be known. */
  share: number | null;
}

/**
 * How a scan compares with what Windows says is used on the drive.
 *
 * Only allocated size is comparable with used space, so this never looks at file
 * lengths. `used` is Windows' figure except on the rare volume where the scan
 * measured more (compression, files written meanwhile): the total must not come
 * out below the part we can name.
 */
export function driveAccounting(state: Pick<ScanState, 'currentPath' | 'drives' | 'progress'>): {
  drive: DriveInfo | null;
  used: number;
  unattributed: number;
} {
  const drive = isDriveRoot(state.currentPath)
    ? state.drives.find((d) => pathKey(d.root) === pathKey(state.currentPath))
    : undefined;
  const scanned = state.progress.allocatedBytesTotal;
  if (!drive) return { drive: null, used: scanned, unattributed: 0 };

  const used = Math.max(drive.totalBytes - drive.freeBytes, scanned);
  return { drive, used, unattributed: used - scanned };
}

type TreeSource = Pick<
  ScanState,
  'currentPath' | 'drives' | 'progress' | 'tree' | 'expanded' | 'topFolders' | 'isScanning' | 'sizeBasis'
>;

/** Flattens the open part of the folder tree into the rows on screen. */
export function buildTreeRows(state: TreeSource, sort: Sort): TreeRow[] {
  const { currentPath, tree, expanded, isScanning, progress, sizeBasis } = state;
  if (!currentPath) return [];

  const { used, unattributed } = driveAccounting(state);
  const rootKey = pathKey(currentPath);
  const root: TreeRow = {
    kind: 'folder',
    key: rootKey,
    path: currentPath,
    name: currentPath,
    depth: 0,
    bytes: progress.bytesTotal,
    // Mid-scan the remainder is only "not reached yet", so it is not claimed.
    allocatedBytes: isScanning ? progress.allocatedBytesTotal : used,
    fileCount: progress.filesScanned,
    measured: true,
    expanded: isScanning || Boolean(expanded[rootKey]),
    share: 1,
  };

  const rows = [root];
  if (!root.expanded) return rows;

  if (isScanning) {
    // The index arrives with the last batch. Until then the first level comes from
    // the running list of large folders, in the places they will keep.
    const firstLevel = state.topFolders.filter((f) => isDirectChild(pathKey(f.path), rootKey));
    rows.push(...entryRows({ folders: firstLevel, files: [] }, root, sort, sizeBasis));
    return rows;
  }

  const gap: TreeRow | null =
    unattributed > 0 && sizeBasis === 'allocated'
      ? {
          kind: 'gap',
          key: '<gap>',
          path: '',
          name: 'Not in any file',
          depth: 1,
          bytes: 0,
          allocatedBytes: unattributed,
          fileCount: 0,
          measured: true,
          expanded: false,
          share: used > 0 ? unattributed / used : 0,
        }
      : null;

  appendChildren(rows, root, gap);
  return rows;

  function appendChildren(out: TreeRow[], parent: TreeRow, extra: TreeRow | null) {
    const view = tree[parent.key];
    const isEmpty = !view || view.folders.length + view.files.length === 0;
    if (!view || (view.loading && isEmpty)) {
      out.push(note(parent, 'Reading folder…'));
      return;
    }
    if (view.error) {
      out.push(note(parent, view.error));
      return;
    }
    if (isEmpty && !extra) {
      out.push(note(parent, 'Empty folder'));
      return;
    }

    for (const row of entryRows(view, parent, sort, sizeBasis, extra)) {
      row.expanded = row.kind === 'folder' && Boolean(expanded[row.key]);
      out.push(row);
      if (row.expanded) appendChildren(out, row, null);
    }
    if (view.truncatedEntries > 0) {
      out.push(
        note(parent, `${formatCount(view.truncatedEntries, 'smaller entry', 'smaller entries')} not shown`),
      );
    }
  }
}

function entryRows(
  view: Pick<DirectoryView, 'folders' | 'files'>,
  parent: TreeRow,
  sort: Sort,
  basis: SizeBasis,
  extra: TreeRow | null = null,
): TreeRow[] {
  const whole = sizeOf(parent, basis);
  const share = (item: { bytes: number; allocatedBytes: number }) =>
    // Files are read live, so one that grew since the scan can exceed its folder.
    parent.measured ? (whole > 0 ? Math.min(1, sizeOf(item, basis) / whole) : 0) : null;
  const common = { depth: parent.depth + 1, expanded: false };

  const rows: TreeRow[] = [
    ...view.folders.map((f): TreeRow => ({
      ...common,
      ...f,
      kind: 'folder',
      key: pathKey(f.path),
      name: leafName(f.path),
      share: f.measured ? share(f) : null,
    })),
    ...view.files.map((f): TreeRow => ({
      ...common,
      ...f,
      kind: 'file',
      key: pathKey(f.path),
      name: leafName(f.path),
      fileCount: 0,
      measured: true,
      share: share(f),
    })),
  ];
  if (extra) rows.push(extra);
  return rows.sort(compareBy(sort, basis));
}

interface Sortable {
  name: string;
  bytes: number;
  allocatedBytes: number;
  fileCount: number;
  measured?: boolean;
}

const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' });

/** Unmeasured folders go last either way: they have no size to rank by. */
export function compareBy(sort: Sort, basis: SizeBasis): (a: Sortable, b: Sortable) => number {
  const direction = sort.descending ? -1 : 1;
  return (a, b) => {
    const aKnown = a.measured !== false;
    const bKnown = b.measured !== false;
    if (sort.by !== 'name' && aKnown !== bKnown) return aKnown ? -1 : 1;

    const difference =
      sort.by === 'name'
        ? collator.compare(a.name, b.name)
        : sort.by === 'files'
          ? a.fileCount - b.fileCount
          : sizeOf(a, basis) - sizeOf(b, basis);
    return difference !== 0 ? difference * direction : collator.compare(a.name, b.name);
  };
}

/** Clicking the active column reverses it; a new one starts the way it is usually read. */
export function nextSort(current: Sort, by: Sort['by']): Sort {
  return current.by === by ? { by, descending: !current.descending } : { by, descending: by !== 'name' };
}

function note(parent: TreeRow, text: string): TreeRow {
  return {
    kind: 'note',
    key: `${parent.key}<note>`,
    path: '',
    name: text,
    depth: parent.depth + 1,
    bytes: 0,
    allocatedBytes: 0,
    fileCount: 0,
    measured: false,
    expanded: false,
    share: null,
  };
}

function isDirectChild(key: string, parentKey: string): boolean {
  const prefix = parentKey + '\\';
  return key.startsWith(prefix) && !key.slice(prefix.length).includes('\\');
}

function leafName(path: string): string {
  const trimmed = path.replace(/[\\/]+$/, '');
  return trimmed.slice(Math.max(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/')) + 1) || path;
}
