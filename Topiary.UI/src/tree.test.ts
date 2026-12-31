import { describe, expect, it } from 'vitest';
import { demoSnapshot } from './demo';
import { buildTreeRows, driveAccounting, nextSort } from './tree';
import type { Sort } from './tree';
import type { DirectoryView, FolderStat, ScanState } from './types';

const bySize: Sort = { by: 'size', descending: true };

const folder = (path: string, allocatedBytes: number, extra: Partial<FolderStat> = {}): FolderStat => ({
  path,
  bytes: allocatedBytes,
  allocatedBytes,
  fileCount: 1,
  measured: true,
  ...extra,
});

const level = (path: string, view: Partial<DirectoryView> = {}): DirectoryView => ({
  path,
  folders: [],
  files: [],
  truncatedEntries: 0,
  error: null,
  loading: false,
  ...view,
});

/** 1000 bytes on the drive, 200 free, of which the scan put 700 in files. */
function state(extra: Partial<ScanState> = {}) {
  return {
    currentPath: 'C:\\',
    drives: [{ root: 'C:\\', label: '', totalBytes: 1000, freeBytes: 200, format: 'NTFS' }],
    progress: { filesScanned: 9, dirsScanned: 3, bytesTotal: 650, allocatedBytesTotal: 700, filesPerSec: 0 },
    isScanning: false,
    sizeBasis: 'allocated',
    topFolders: [],
    expanded: { 'c:': true },
    tree: {
      'c:': level('C:\\', {
        folders: [folder('C:\\Small', 200), folder('C:\\Large', 400)],
        files: [{ path: 'C:\\page.sys', bytes: 100, allocatedBytes: 100 }],
      }),
    },
    ...extra,
  } as ScanState;
}

const names = (s: ScanState, sort = bySize) => buildTreeRows(s, sort).map((r) => r.name);

describe('tree rows', () => {
  it('lists folders and files together, biggest first, with the unexplained space among them', () => {
    // 800 used - 700 attributed = 100 that no file explains.
    expect(names(state())).toEqual(['C:\\', 'Large', 'Small', 'Not in any file', 'page.sys']);
  });

  it('adds up: the root is the used space, and its children account for all of it', () => {
    const [root, ...children] = buildTreeRows(state(), bySize);

    expect(root.allocatedBytes).toBe(800);
    expect(children.reduce((sum, r) => sum + r.allocatedBytes, 0)).toBe(800);
    expect(children.reduce((sum, r) => sum + r.share!, 0)).toBeCloseTo(1);
  });

  it('does not compare file lengths with used space', () => {
    expect(names(state({ sizeBasis: 'logical' }))).not.toContain('Not in any file');
  });

  it('puts the contents of an open folder directly under it, one level in', () => {
    const s = state();
    s.expanded['c:\\large'] = true;
    s.tree['c:\\large'] = level('C:\\Large', { folders: [folder('C:\\Large\\inner', 100)] });
    const rows = buildTreeRows(s, bySize);

    expect(rows[2]).toMatchObject({ name: 'inner', depth: 2, share: 0.25 });
  });

  it('never gives a folder the scan missed a size or a share', () => {
    const s = state();
    s.tree['c:'].folders.push(folder('C:\\Locked', 0, { measured: false }));

    for (const descending of [true, false]) {
      const last = buildTreeRows(s, { by: 'size', descending }).at(-1)!;
      expect(last).toMatchObject({ name: 'Locked', measured: false, share: null });
    }
  });

  it('says when smaller entries were left out', () => {
    const s = state();
    s.tree['c:'].truncatedEntries = 12;

    expect(buildTreeRows(s, bySize).at(-1)).toMatchObject({ kind: 'note', name: '12 smaller entries not shown' });
  });

  it('shows a folder that could not be read as a message, not as empty', () => {
    const s = state();
    s.expanded['c:\\large'] = true;
    s.tree['c:\\large'] = level('C:\\Large', { error: 'Access denied' });

    expect(names(s)).toContain('Access denied');
    expect(names(s)).not.toContain('Empty folder');
  });

  it('shows the first level while scanning, without calling the rest unexplained', () => {
    const s = state({
      isScanning: true,
      tree: {},
      expanded: {},
      topFolders: [folder('C:\\Large\\inner', 90), folder('C:\\Large', 100)],
    });

    expect(names(s)).toEqual(['C:\\', 'Large']);
    expect(buildTreeRows(s, bySize)[0].allocatedBytes).toBe(700);
  });

  it('sorts names the way Explorer does', () => {
    const s = state();
    s.tree['c:'] = level('C:\\', { folders: ['C:\\v10', 'C:\\v9', 'C:\\V1'].map((p) => folder(p, 1)) });
    const sorted = names(s, { by: 'name', descending: false }).filter((n) => /^v/i.test(n));

    expect(sorted).toEqual(['V1', 'v9', 'v10']);
  });
});

describe('sorting', () => {
  it('starts sizes at the big end and names at A, then reverses', () => {
    expect(nextSort(bySize, 'name')).toEqual({ by: 'name', descending: false });
    expect(nextSort(bySize, 'files')).toEqual({ by: 'files', descending: true });
    expect(nextSort(bySize, 'size')).toEqual({ by: 'size', descending: false });
  });
});

describe('drive accounting', () => {
  it('leaves a folder scan out of any comparison with the drive', () => {
    expect(driveAccounting(state({ currentPath: 'C:\\Large' }))).toEqual({ drive: null, used: 700, unattributed: 0 });
  });

  it('never reports less used than the scan found', () => {
    const s = state();
    s.progress.allocatedBytesTotal = 850;

    expect(driveAccounting(s)).toMatchObject({ used: 850, unattributed: 0 });
  });
});

describe('the sample data', () => {
  it('agrees with itself, since the README shows it', () => {
    const demo = demoSnapshot() as ScanState;
    const [root, ...children] = buildTreeRows({ ...demo, sizeBasis: 'allocated' }, bySize);

    expect(children.reduce((sum, r) => sum + r.allocatedBytes, 0)).toBe(root.allocatedBytes);
    // Every sample file has a type, give or take rounding to whole bytes.
    const byType = demo.byExtension.reduce((sum, e) => sum + e.bytes, 0);
    expect(Math.abs(byType - demo.progress.bytesTotal)).toBeLessThan(1000);
  });
});
