import { describe, expect, it } from 'vitest';
import {
  buildCategorySlices,
  describeCoverage,
  formatBytes,
  formatCount,
  isExactMeasurement,
  isWithin,
  folderAbove,
  formatShare,
  parentPath,
  pathKey,
  sizeOf,
} from './utils';
import type { Coverage } from './types';

const complete: Coverage = {
  excludedBytes: 0,
  excludedFiles: 0,
  excludedDirectories: 0,
  unreadableDirectories: 0,
  skippedReparsePoints: 0,
  deduplicatedHardLinks: 0,
  deduplicatedBytes: 0,
  excludedRoots: [],
  unreadableSamples: [],
  countsHardLinksOnce: true,
  allocatedSizeMeasured: true,
  isComplete: true,
  filesystemMetadataBytes: 0,
};

describe('size basis', () => {
  it('picks the file length or the space on disk', () => {
    const item = { bytes: 1000, allocatedBytes: 4096 };

    expect(sizeOf(item, 'logical')).toBe(1000);
    expect(sizeOf(item, 'allocated')).toBe(4096);
  });

  it('reports a sparse file as smaller on disk than its length', () => {
    // A 40 GB virtual disk that has only written 2 GB. Reporting 40 GB as
    // "space used" is the single most misleading number a disk analyzer can show.
    const vhdx = { bytes: 40_000_000_000, allocatedBytes: 2_000_000_000 };

    expect(sizeOf(vhdx, 'allocated')).toBeLessThan(sizeOf(vhdx, 'logical'));
  });

  it('folds categories using the chosen basis', () => {
    const byExtension = [
      { extension: '.mp4', bytes: 100, allocatedBytes: 400, fileCount: 1 },
      { extension: '.txt', bytes: 100, allocatedBytes: 400, fileCount: 1 },
    ];

    const logical = buildCategorySlices(byExtension, 200, 'logical');
    const allocated = buildCategorySlices(byExtension, 800, 'allocated');

    expect(logical.find((s) => s.id === 'video')!.bytes).toBe(100);
    expect(allocated.find((s) => s.id === 'video')!.bytes).toBe(400);
  });

  it('puts bytes the reported extensions do not cover into Other', () => {
    const slices = buildCategorySlices(
      [{ extension: '.mp4', bytes: 100, allocatedBytes: 100, fileCount: 1 }],
      500,
      'logical',
    );

    expect(slices.find((s) => s.id === 'other')!.bytes).toBe(400);
  });
});

describe('coverage disclosure', () => {
  it('says nothing when the scan was complete', () => {
    expect(describeCoverage(complete)).toBeNull();
    expect(describeCoverage(null)).toBeNull();
  });

  it('names excluded space', () => {
    const note = describeCoverage({
      ...complete,
      isComplete: false,
      excludedBytes: 5 * 1024 ** 3,
      excludedDirectories: 2,
    });

    expect(note).toContain('5.0 GB');
    expect(note).toContain('2 folders you excluded');
  });

  it('describes filesystem metadata without calling it an excluded folder', () => {
    // The MFT engine reports NTFS's own structures. They are not something the
    // caller left out, so they must not be phrased as an exclusion — and they are
    // still worth stating, because they explain part of the gap against Windows.
    const note = describeCoverage({ ...complete, filesystemMetadataBytes: 2.6 * 1024 ** 3 });

    expect(note).toContain('2.6 GB');
    expect(note).toContain("filesystem's own bookkeeping");
    expect(note).not.toContain('excluded');
  });

  it('names folders it could not read', () => {
    const note = describeCoverage({ ...complete, isComplete: false, unreadableDirectories: 12 });

    expect(note).toContain('12 folders could not be read');
  });

  it('uses the singular for a single folder', () => {
    const note = describeCoverage({ ...complete, isComplete: false, unreadableDirectories: 1 });

    expect(note).toContain('1 folder could not be read');
  });

  it('reports hard-link deduplication as an explanation, not a loss', () => {
    const note = describeCoverage({
      ...complete,
      isComplete: false,
      deduplicatedHardLinks: 40_000,
      deduplicatedBytes: 8 * 1024 ** 3,
    });

    expect(note).toContain('counted once');
    expect(note).toContain('8.0 GB of shared data');
  });

  it('joins several reasons', () => {
    const note = describeCoverage({
      ...complete,
      isComplete: false,
      unreadableDirectories: 3,
      skippedReparsePoints: 5,
    });

    expect(note).toContain('3 folders could not be read');
    expect(note).toContain('5 junctions were not followed');
  });
});

describe('exactness', () => {
  it('is exact only when nothing was missed, links were counted once, and space was measured', () => {
    expect(isExactMeasurement(complete)).toBe(true);
    expect(isExactMeasurement({ ...complete, isComplete: false })).toBe(false);
    expect(isExactMeasurement({ ...complete, countsHardLinksOnce: false })).toBe(false);
    expect(isExactMeasurement({ ...complete, allocatedSizeMeasured: false })).toBe(false);
    expect(isExactMeasurement(null)).toBe(false);
  });
});

describe('paths', () => {
  it('finds the containing folder', () => {
    expect(parentPath('C:\\Users\\you\\file.txt')).toBe('C:\\Users\\you');
    expect(parentPath('C:\\Users\\you\\')).toBe('C:\\Users');
  });

  it('does not climb above a drive root', () => {
    expect(parentPath('C:\\')).toBe('C:');
  });

  it('names the drive root, not the current directory on it, as the folder above', () => {
    expect(folderAbove('C:\\Windows')).toBe('C:\\');
    expect(folderAbove('C:\\Users\\you')).toBe('C:\\Users');
  });

  it('gives every spelling of a folder one key', () => {
    expect(new Set(['C:\\Users\\', 'c:/users', 'C:\\USERS'].map(pathKey)).size).toBe(1);
    expect(pathKey('C:\\')).toBe(pathKey('c:'));
  });
});

describe('formatting', () => {
  it('never shows a small share as nothing', () => {
    expect(formatShare(0.00001)).toBe('<0.1%');
    expect(formatShare(0)).toBe('0.0%');
    expect(formatShare(0.2431)).toBe('24.3%');
  });

  it('scales units and keeps whole bytes whole', () => {
    expect(formatBytes(512)).toBe('512 B');
    expect(formatBytes(1024)).toBe('1.0 KB');
    expect(formatBytes(1024 ** 3)).toBe('1.0 GB');
  });

  it('agrees the noun with the count', () => {
    expect(formatCount(1, 'file')).toBe('1 file');
    expect(formatCount(0, 'file')).toBe('0 files');
    expect(formatCount(2, 'file')).toBe('2 files');
    expect(formatCount(1, 'smaller entry', 'smaller entries')).toBe('1 smaller entry');
    expect(formatCount(3, 'smaller entry', 'smaller entries')).toBe('3 smaller entries');
  });

  it('groups digits the way the rest of the UI does', () => {
    expect(formatCount(1822894, 'file')).toBe('1,822,894 files');
  });
});

describe('coverage reads as English for a single item', () => {
  it('uses singular nouns and verbs when exactly one thing happened', () => {
    const one: Coverage = {
      ...complete,
      isComplete: false,
      unreadableDirectories: 1,
      skippedReparsePoints: 1,
      deduplicatedHardLinks: 1,
      deduplicatedBytes: 4096,
    };
    const sentence = describeCoverage(one) ?? '';
    expect(sentence).toContain('1 folder could not be read');
    expect(sentence).toContain('1 junction was not followed');
    expect(sentence).toContain('1 hard-linked file was counted once');
    expect(sentence).not.toContain('1 folders');
    expect(sentence).not.toContain('1 junctions');
  });
});

describe('scan scope', () => {
  it('a folder is within its own scan root', () => {
    expect(isWithin('C:\\Users', 'C:\\Users')).toBe(true);
    expect(isWithin('C:\\Users\\', 'C:\\Users')).toBe(true);
  });

  it('descendants are within scope', () => {
    expect(isWithin('C:\\Users\\you\\Documents', 'C:\\Users')).toBe(true);
  });

  it('ancestors and siblings are not', () => {
    // Breadcrumbs use this to stop navigating above the scan, where every folder
    // size is unknown and would otherwise render as a misleading zero.
    expect(isWithin('C:\\', 'C:\\Users')).toBe(false);
    expect(isWithin('C:\\Windows', 'C:\\Users')).toBe(false);
  });

  it('does not mistake a name prefix for containment', () => {
    expect(isWithin('C:\\UsersData', 'C:\\Users')).toBe(false);
  });

  it('is case-insensitive, like Windows', () => {
    expect(isWithin('c:\\users\\you', 'C:\\Users')).toBe(true);
  });

  it('treats a whole-drive scan as containing everything on it', () => {
    expect(isWithin('C:\\Windows\\System32', 'C:\\')).toBe(true);
  });
});
