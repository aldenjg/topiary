// Utility functions for formatting, categorization, and the WebView2 bridge
import type { Coverage, ExtStat, FromWebMessage, SizeBasis, ToWebMessage } from './types';

export function formatBytes(bytes: number, decimals?: number): string {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let size = bytes;
  let unitIndex = 0;

  while (size >= 1024 && unitIndex < units.length - 1) {
    size /= 1024;
    unitIndex++;
  }

  const digits = unitIndex === 0 ? 0 : decimals ?? (size >= 100 ? 0 : 1);
  return `${size.toFixed(digits)} ${units[unitIndex]}`;
}

export function formatNumber(num: number): string {
  return new Intl.NumberFormat().format(num);
}

/**
 * "1 file", "2 files" — never "1 files". Counts here are routinely one: a folder
 * with a single child, an extension with a single file, the first instant of a
 * scan. A tool whose whole claim is careful accounting cannot afford to look
 * careless in the one place a reader checks it against something they can see.
 */
export function formatCount(count: number, singular: string, pluralForm?: string): string {
  const word = count === 1 ? singular : (pluralForm ?? `${singular}s`);
  return `${formatNumber(count)} ${word}`;
}

export function formatDuration(ms: number): string {
  if (ms < 1000) return `${ms}ms`;
  if (ms < 60000) return `${(ms / 1000).toFixed(1)}s`;
  return `${Math.floor(ms / 60000)}m ${Math.floor((ms % 60000) / 1000)}s`;
}

/** A fraction as "24.3%". Something too small to show is not shown as zero. */
export function formatShare(share: number): string {
  if (share > 0 && share < 0.001) return '<0.1%';
  return `${(share * 100).toFixed(1)}%`;
}

export function cn(...classes: (string | undefined | null | false)[]): string {
  return classes.filter(Boolean).join(' ');
}

// ---------------------------------------------------------------------------
// Storage categories — a breakdown derived from extensions.
// The colors are in index.css, chosen so any two can sit side by side in the
// treemap. "Other" is a neutral, never a hue.
// ---------------------------------------------------------------------------

export interface Category {
  id: string;
  label: string;
  color: string; // CSS custom property reference
}

export const CATEGORIES: Category[] = [
  { id: 'apps', label: 'Apps & System', color: 'var(--color-cat-apps)' },
  { id: 'video', label: 'Video', color: 'var(--color-cat-video)' },
  { id: 'photos', label: 'Photos', color: 'var(--color-cat-photos)' },
  { id: 'audio', label: 'Audio', color: 'var(--color-cat-audio)' },
  { id: 'docs', label: 'Documents', color: 'var(--color-cat-docs)' },
  { id: 'code', label: 'Code & Dev', color: 'var(--color-cat-code)' },
  { id: 'archives', label: 'Archives', color: 'var(--color-cat-archives)' },
  { id: 'other', label: 'Other', color: 'var(--color-cat-other)' },
];

const EXTENSION_CATEGORY: Record<string, string> = {};

function register(id: string, extensions: string[]) {
  for (const extension of extensions) EXTENSION_CATEGORY[extension] = id;
}

register('apps', ['.exe', '.dll', '.msi', '.msp', '.msu', '.sys', '.drv', '.ocx', '.cpl', '.mui', '.winmd', '.efi', '.appx', '.msix', '.cat']);
register('video', ['.mp4', '.mkv', '.avi', '.mov', '.wmv', '.webm', '.m2ts', '.mts', '.mpg', '.mpeg', '.flv', '.ts']);
register('photos', ['.jpg', '.jpeg', '.png', '.gif', '.heic', '.webp', '.bmp', '.tif', '.tiff', '.svg', '.ico', '.raw', '.cr2', '.cr3', '.nef', '.arw', '.dng', '.psd', '.ai']);
register('audio', ['.mp3', '.wav', '.flac', '.m4a', '.aac', '.ogg', '.opus', '.wma', '.mid', '.aif', '.aiff']);
register('docs', ['.pdf', '.docx', '.doc', '.xlsx', '.xls', '.pptx', '.ppt', '.txt', '.md', '.rtf', '.csv', '.odt', '.ods', '.epub', '.one', '.msg', '.eml']);
register('code', ['.js', '.mjs', '.cjs', '.ts', '.jsx', '.tsx', '.map', '.json', '.cs', '.java', '.class', '.py', '.pyc', '.c', '.cpp', '.h', '.hpp', '.css', '.scss', '.html', '.xml', '.yml', '.yaml', '.toml', '.pdb', '.obj', '.lib', '.a', '.o', '.nupkg', '.jar', '.go', '.rs', '.rb', '.php', '.sql', '.sh', '.ps1', '.psm1', '.bat', '.cmd', '.vsix', '.wasm', '.node']);
register('archives', ['.zip', '.rar', '.7z', '.tar', '.gz', '.bz2', '.xz', '.zst', '.iso', '.vhd', '.vhdx', '.img', '.wim', '.esd', '.cab', '.bak', '.dmg', '.pak', '.pack', '.idx']);

export function categorize(extension: string): string {
  return EXTENSION_CATEGORY[extension.toLowerCase()] ?? 'other';
}

export interface CategorySlice extends Category {
  bytes: number;
  fileCount: number;
}

/**
 * Folds extension stats into category slices, sorted by size. Bytes not covered
 * by the reported extensions (the engine sends the top 50) fall into "Other".
 */
export function buildCategorySlices(
  byExtension: ExtStat[],
  bytesTotal: number,
  basis: SizeBasis = 'logical',
): CategorySlice[] {
  const totals = new Map<string, { bytes: number; fileCount: number }>();
  let covered = 0;

  for (const ext of byExtension) {
    const id = categorize(ext.extension);
    const size = sizeOf(ext, basis);
    const entry = totals.get(id) ?? { bytes: 0, fileCount: 0 };
    entry.bytes += size;
    entry.fileCount += ext.fileCount;
    totals.set(id, entry);
    covered += size;
  }

  const uncovered = Math.max(0, bytesTotal - covered);
  if (uncovered > 0) {
    const other = totals.get('other') ?? { bytes: 0, fileCount: 0 };
    other.bytes += uncovered;
    totals.set('other', other);
  }

  return CATEGORIES
    .map((category) => ({ ...category, ...(totals.get(category.id) ?? { bytes: 0, fileCount: 0 }) }))
    .filter((slice) => slice.bytes > 0)
    .sort((a, b) => (a.id === 'other' ? 1 : b.id === 'other' ? -1 : b.bytes - a.bytes));
}

/** "C:\Users\you\AppData" -> "AppData" (drive roots stay as-is) */
export function baseName(path: string): string {
  const trimmed = path.replace(/[\\/]+$/, '');
  const index = Math.max(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/'));
  return index >= 0 && index < trimmed.length - 1 ? trimmed.slice(index + 1) : path;
}

export function isDriveRoot(path: string): boolean {
  return /^[A-Za-z]:[\\/]?$/.test(path.trim());
}

// ---------------------------------------------------------------------------
// WebView2 bridge
// ---------------------------------------------------------------------------

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage: (message: FromWebMessage) => void;
        addEventListener: (event: string, callback: (event: { data: ToWebMessage }) => void) => void;
      };
    };
  }
}

export function hasBridge(): boolean {
  return Boolean(window.chrome?.webview);
}

export function postMessage(message: FromWebMessage): void {
  if (window.chrome?.webview) {
    window.chrome.webview.postMessage(message);
  } else {
    console.log('WebView2 not available, message:', message);
  }
}

export function addMessageListener(callback: (message: ToWebMessage) => void): void {
  if (window.chrome?.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
      callback(event.data);
    });
  } else {
    console.log('WebView2 not available for message listening');
  }
}

// ---------------------------------------------------------------------------
// Size basis and coverage
//
// A disk analyzer that reports only file lengths is telling you about the files,
// not about the disk. Both numbers are always available; these helpers pick one
// and explain the difference where it matters.
// ---------------------------------------------------------------------------

/** Picks the logical length or the space actually occupied, per the chosen basis. */
export function sizeOf(item: { bytes: number; allocatedBytes: number }, basis: SizeBasis): number {
  return basis === 'allocated' ? item.allocatedBytes : item.bytes;
}

export const SIZE_BASIS_LABEL: Record<SizeBasis, string> = {
  logical: 'Size',
  allocated: 'Size on disk',
};

export const SIZE_BASIS_HINT: Record<SizeBasis, string> = {
  logical: "The length of each file, as Explorer's Size column reports it.",
  allocated:
    'The space the volume actually gives each file. Lower for sparse, compressed and ' +
    'cloud-only files, higher elsewhere because of cluster rounding. This is the number ' +
    'that can be compared with free space.',
};

/**
 * One short sentence describing what a scan's total does and does not contain,
 * or null when there is nothing to disclose.
 *
 * Filesystem metadata is described even for a scan that is otherwise complete:
 * it is not a gap in the scan, but it is space on the volume that belongs to no
 * file, so it is part of the answer to "why is this less than Windows says?".
 */
export function describeCoverage(coverage: Coverage | null): string | null {
  if (!coverage) return null;

  const parts: string[] = [];
  if (coverage.excludedBytes > 0) {
    parts.push(
      `${formatBytes(coverage.excludedBytes)} in ` +
        `${formatCount(coverage.excludedDirectories, 'folder')} you excluded is not counted`,
    );
  }
  if (coverage.unreadableDirectories > 0) {
    parts.push(
      `${formatCount(coverage.unreadableDirectories, 'folder')} could not be read`,
    );
  }
  if (coverage.skippedReparsePoints > 0) {
    parts.push(
      `${formatCount(coverage.skippedReparsePoints, 'junction')} ${
        coverage.skippedReparsePoints === 1 ? 'was' : 'were'
      } not followed`,
    );
  }
  if (coverage.deduplicatedHardLinks > 0) {
    parts.push(
      `${formatCount(coverage.deduplicatedHardLinks, 'hard-linked file')} ${
        coverage.deduplicatedHardLinks === 1 ? 'was' : 'were'
      } counted once (${formatBytes(coverage.deduplicatedBytes)} of shared data)`,
    );
  }
  if (coverage.filesystemMetadataBytes > 0) {
    parts.push(
      // "of the volume", not a bare figure: this is a slice of the space already
      // described above, and a reader must not add it to the unattributed total.
      `${formatBytes(coverage.filesystemMetadataBytes)} of the volume is the filesystem's own bookkeeping ` +
        `($MFT, the change journal, the transaction log), which belongs to no file`,
    );
  }

  return parts.length > 0 ? parts.join(' · ') : null;
}

/** Whether a scan's totals can honestly be compared against the drive's capacity. */
export function isExactMeasurement(coverage: Coverage | null): boolean {
  return Boolean(coverage?.isComplete && coverage.countsHardLinksOnce && coverage.allocatedSizeMeasured);
}

/** "C:\Users\you\file.txt" -> "C:\Users\you". */
export function parentPath(path: string): string {
  const trimmed = path.replace(/[\\/]+$/, '');
  const index = Math.max(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/'));
  return index > 1 ? trimmed.slice(0, index) : trimmed;
}

/** The folder holding `path`. Unlike `parentPath`, a drive keeps its separator: "C:\\". */
export function folderAbove(path: string): string {
  const parent = parentPath(path);
  return /^[A-Za-z]:$/.test(parent) ? parent + '\\' : parent;
}

/** One spelling per folder, so "C:\\", "C:" and "c:/" are the same key. */
export function pathKey(path: string): string {
  return path.replace(/\//g, '\\').replace(/\\+$/, '').toLowerCase();
}

/** True when `path` is `root` or lies inside it. */
export function isWithin(path: string, root: string): boolean {
  const base = pathKey(root);
  const target = pathKey(path);
  return base.length === 0 || target === base || target.startsWith(base + '\\');
}

/** The clipboard API can be refused without a prompt; the older command cannot. */
export async function copyText(text: string): Promise<void> {
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    const onCopy = (event: ClipboardEvent) => {
      event.clipboardData?.setData('text/plain', text);
      event.preventDefault();
    };
    document.addEventListener('copy', onCopy);
    document.execCommand('copy');
    document.removeEventListener('copy', onCopy);
  }
}
