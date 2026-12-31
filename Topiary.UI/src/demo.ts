import type { DirectoryView, FileStat, FolderStat, RecycleItem, ScanState } from './types';
import { pathKey } from './utils';

// -----------------------------------------------------------------------
// Browser demo mode: `npm run dev` + open /?demo to preview the UI with
// realistic SAMPLE data when no WebView2 bridge exists. Never active in
// the app — the desktop app always has the bridge and shows real drives.
// -----------------------------------------------------------------------

const gb = (n: number) => Math.round(n * 1024 ** 3);
const onDisk = (n: number) => Math.round(gb(n) * 1.01);

type Entry = Folder | File;
interface File {
  name: string;
  size: number;
}
interface Folder {
  name: string;
  children: Entry[];
  /** Contents the sample does not itemise. */
  rest: { size: number; files: number };
}

const file = (name: string, size: number): File => ({ name, size });
const folder = (name: string, size: number, files: number, children: Entry[] = []): Folder => ({
  name,
  children,
  rest: { size, files },
});

const DRIVE = folder('C:', 0, 0, [
  folder('Users', 0, 0, [
    folder('you', 0, 0, [
      folder('AppData', 0, 0, [
        folder('Local', 21.6, 142210, [
          folder('Docker', 0, 0, [folder('wsl', 0, 0, [folder('data', 0, 0, [file('ext4.vhdx', 18.4)])])]),
          folder('Packages', 17.2, 61204),
          folder('GameStudio', 3.1, 2210, [folder('content', 0, 0, [file('assets.pak', 4.6)])]),
          folder('Programs', 12.4, 48115),
          folder('Temp', 11.8, 38402),
          folder('npm-cache', 9.8, 38649),
        ]),
        folder('Roaming', 0, 0, [
          folder('Example', 7.3, 21804, [file('cache.db', 1.9)]),
          folder('Code', 12.6, 48210),
          folder('Music Player', 9.5, 25045),
        ]),
        folder('LocalLow', 0.9, 1204),
      ]),
      folder('Videos', 12.3, 410, [
        file('capture-2026-02-14.mp4', 9.1),
        file('screen-recording-2026-01-08.mp4', 3.4),
      ]),
      folder('Documents', 14.8, 20816, [file('archive-2025.zip', 3.9)]),
      folder('Downloads', 6.7, 1930, [file('ubuntu-24.04.iso', 5.1), file('windows-insider.iso', 2.4)]),
      folder('Pictures', 9.4, 12733),
      folder('Desktop', 1.4, 214),
    ]),
    folder('Public', 0.3, 38),
  ]),
  folder('Windows', 0, 0, [
    folder('Installer', 36.6, 2291, [file('c8f1e0a2.msi', 1.5)]),
    folder('WinSxS', 9.7, 214880),
    folder('System32', 7.9, 71204),
    folder('SoftwareDistribution', 2.6, 9120),
    folder('Fonts', 1.3, 23376),
  ]),
  folder('Program Files (x86)', 0, 0, [
    folder('Steam', 41.2, 39802),
    folder('Microsoft Visual Studio', 9.8, 21044),
    folder('Common Files', 4.6, 6431),
  ]),
  folder('Program Files', 0, 0, [
    folder('Example Suite', 5.2, 31240, [folder('resources', 0, 0, [file('models.bin', 2.9)])]),
    folder('dotnet', 6.1, 28410),
    folder('Common Files', 8.2, 28562),
  ]),
  folder('ProgramData', 11.9, 42816),
  folder('dev', 7.2, 96214),
  folder('$Recycle.Bin', 6.0, 318),
  folder('$WINDOWS.~BT', 3.0, 7204),
  folder('Recovery', 0.3, 12),
  file('hiberfil.sys', 6.4),
  file('pagefile.sys', 5.8),
]);

const folders = new Map<string, FolderStat>();
const files: FileStat[] = [];
const listings = new Map<string, { folders: FolderStat[]; files: FileStat[] }>();

const TOTAL = measure(DRIVE, 'C:\\');

function measure(entry: Folder, path: string): FolderStat {
  const total: FolderStat = {
    path,
    bytes: gb(entry.rest.size),
    allocatedBytes: onDisk(entry.rest.size),
    fileCount: entry.rest.files,
    measured: true,
  };
  const listing: { folders: FolderStat[]; files: FileStat[] } = { folders: [], files: [] };

  for (const child of entry.children) {
    const childPath = (path.endsWith('\\') ? path : path + '\\') + child.name;
    if ('children' in child) {
      const stat = measure(child, childPath);
      listing.folders.push(stat);
      total.bytes += stat.bytes;
      total.allocatedBytes += stat.allocatedBytes;
      total.fileCount += stat.fileCount;
    } else {
      const stat = { path: childPath, bytes: gb(child.size), allocatedBytes: onDisk(child.size) };
      listing.files.push(stat);
      files.push(stat);
      total.bytes += stat.bytes;
      total.allocatedBytes += stat.allocatedBytes;
      total.fileCount += 1;
    }
  }

  folders.set(pathKey(path), total);
  listings.set(pathKey(path), listing);
  return total;
}

/** One level of the sample tree, shaped like the host's answer. */
export function demoListing(path: string): DirectoryView {
  const listing = listings.get(pathKey(path)) ?? { folders: [], files: [] };
  return {
    path,
    ...listing,
    truncatedEntries: 0,
    error: listing.folders.length + listing.files.length === 0 ? 'The sample data stops here.' : null,
    loading: false,
  };
}

/**
 * What the desktop app would answer, near enough to preview the dialog. The real
 * rules are RecycleGuard's, in the host, and only the host can delete anything.
 */
export function demoRecycle(path: string): RecycleItem & { refusal: string | null } {
  const stat = folders.get(pathKey(path));
  const single = files.find((f) => f.path === path);
  const isProtected =
    /^C:\\($|Windows|Program|Recovery|Users$|Users\\Public|\$|[^\\]+\.sys$)/i.test(path) ||
    /^C:\\Users\\you(\\(AppData(\\(Local|LocalLow|Roaming))?|Videos|Documents|Downloads|Pictures|Desktop))?$/i.test(path);

  return {
    isDirectory: Boolean(stat),
    bytes: stat?.bytes ?? single?.bytes ?? 0,
    allocatedBytes: stat?.allocatedBytes ?? single?.allocatedBytes ?? 0,
    fileCount: stat?.fileCount ?? 1,
    warning: null,
    refusal: isProtected ? 'Windows or installed apps depend on this, so Topiary leaves it alone.' : null,
  };
}

export function demoSnapshot(): Partial<ScanState> {
  const ext = (extension: string, size: number, fileCount: number) => ({
    extension,
    bytes: gb(size),
    allocatedBytes: onDisk(size),
    fileCount,
  });
  const rootKey = pathKey(TOTAL.path);
  const free = gb(81);

  return {
    scanId: 'demo',
    drives: [
      // Slightly more is used than the scan attributes to files, as on any real
      // volume. A scan total above the used space would contradict itself.
      {
        root: 'C:\\',
        label: 'Sample System',
        totalBytes: TOTAL.allocatedBytes + gb(3.6) + free,
        freeBytes: free,
        format: 'NTFS',
      },
      { root: 'D:\\', label: 'Sample Data', totalBytes: gb(931), freeBytes: gb(412), format: 'NTFS' },
    ],
    isScanning: false,
    hasResults: true,
    currentPath: TOTAL.path,
    scanEngine: 'Fast scan',
    scanEngineDetail: 'NTFS master file table, read by an elevated helper process',
    // The rate measured on the reference machine (docs/BENCHMARKS.md: 1,877,979
    // files in 12.3 s), applied to this file count. The README screenshot is taken
    // from this data, so a faster figure here would be a performance claim.
    elapsedMs: Math.round(TOTAL.fileCount / 152.68),
    progress: {
      filesScanned: TOTAL.fileCount,
      dirsScanned: 288_412,
      bytesTotal: TOTAL.bytes,
      allocatedBytesTotal: TOTAL.allocatedBytes,
      filesPerSec: 152_680,
    },
    coverage: {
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
      filesystemMetadataBytes: gb(2.6),
    },
    topFolders: [...folders.values()].filter((f) => f !== TOTAL).sort((a, b) => b.bytes - a.bytes),
    byExtension: [
      ext('.dll', 42.8, 85230),
      ext('.msp', 34.6, 172),
      ext('.vhdx', 33.1, 7),
      ext('<no extension>', 24.4, 146104),
      ext('.exe', 22.8, 9636),
      ext('.mp4', 21.3, 355),
      ext('.pak', 14.9, 501),
      ext('.jpg', 8.6, 10412),
      ext('.pdb', 7.7, 3120),
      ext('.json', 5.2, 210044),
      ext('.msi', 4.9, 388),
      ext('.mp3', 4.1, 2210),
      ext('.pdf', 3.8, 1650),
      ext('.zip', 3.3, 913),
      ext('.png', 2.9, 44120),
    ],
    largestFiles: [...files].sort((a, b) => b.bytes - a.bytes),
    tree: { [rootKey]: demoListing(TOTAL.path) },
    expanded: { [rootKey]: true },
    selection: { folders: TOTAL.path, files: null },
    hasApiKey: true,
    apiKeySource: 'stored',
    aiConsent: false,
    aiStatus: 'idle',
    aiInsights: [],
    appInfo: { version: '1.0.0', isElevated: false, webView2Version: 'demo' },
  };
}
