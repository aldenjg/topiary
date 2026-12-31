import type { DirectoryView, ExtStat, FileStat, FolderStat, RecycleItem, ScanState, TreemapItem } from './types';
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
  /** Small files the sample does not list, by extension: how much of `size` each has. */
  rest: { size: number; files: number; types: Mix };
}
type Mix = Record<string, number>;

const file = (name: string, size: number): File => ({ name, size });
const folder = (name: string, size: number, files: number, types: Mix, children: Entry[] = []): Folder => ({
  name,
  children,
  rest: { size, files, types },
});
/** A folder that holds nothing but what is listed. */
const parent = (name: string, children: Entry[]) => folder(name, 0, 0, {}, children);
/** `count` files that shrink steadily and add up to `size`. */
const series = (name: (n: number) => string, count: number, size: number): File[] => {
  const weights = Array.from({ length: count }, (_, i) => 0.86 ** i);
  const whole = weights.reduce((a, b) => a + b, 0);
  return weights.map((w, i) => file(name(i + 1), (size * w) / whole));
};
const two = (n: number) => String(n).padStart(2, '0');

const PROGRAM: Mix = { '.dll': 0.55, '.exe': 0.2, '.json': 0.04, '.png': 0.03, '.dat': 0.18 };
const WEB: Mix = { '.js': 0.45, '.map': 0.2, '.json': 0.15, '': 0.2 };
const CACHE: Mix = { '': 0.6, '.js': 0.15, '.png': 0.1, '.tmp': 0.15 };

const DRIVE = parent('C:', [
  parent('Users', [
    parent('you', [
      parent('AppData', [
        folder('Local', 1.6, 9210, CACHE, [
          parent('Docker', [parent('wsl', [parent('data', [file('ext4.vhdx', 18.4)])])]),
          folder('Packages', 3.4, 41204, CACHE, [
            parent('LinuxDistro', [parent('LocalState', [file('ext4.vhdx', 11.2)])]),
            folder('PhotoEditor', 0.6, 912, PROGRAM, series((n) => `preview-cache-${two(n)}.db`, 6, 2)),
          ]),
          folder('GameStudio', 1.1, 2210, PROGRAM, [
            parent('content', [file('assets.pak', 4.6), ...series((n) => `level-${two(n)}.pak`, 9, 2)]),
          ]),
          folder('Programs', 4.2, 48115, PROGRAM, [
            folder('Editor', 2.1, 12080, PROGRAM),
            folder('Python312', 3.3, 61022, { '.py': 0.2, '.pyc': 0.3, '.dll': 0.35, '.lib': 0.15 }),
            folder('Chat', 1.6, 4210, WEB, series((n) => `app-${n}.asar`, 3, 1.2)),
          ]),
          folder('Browser', 4.4, 40602, CACHE, series((n) => `data_${n}`, 5, 5.4)),
          folder('Temp', 5.2, 38402, { '.tmp': 0.5, '.log': 0.2, '.cab': 0.3 }, series((n) => `setup-${two(n)}.cab`, 5, 6.6)),
          folder('npm-cache', 9.8, 78649, WEB),
          folder('NuGet', 6.4, 21040, { '.nupkg': 0.5, '.dll': 0.4, '.xml': 0.1 }),
        ]),
        parent('Roaming', [
          folder('Example', 3.1, 21804, CACHE, [file('cache.db', 1.9), ...series((n) => `session-${two(n)}.db`, 6, 4.2)]),
          folder('Code', 5.4, 48210, WEB, [
            folder('extensions', 7.2, 30120, { ...WEB, '': 0.05, '.node': 0.15 }),
          ]),
          folder('Music Player', 1.2, 24020, CACHE, series((n) => `album-${two(n)}.flac`, 26, 8.3)),
        ]),
        folder('LocalLow', 0.9, 1204, CACHE),
      ]),
      folder('Videos', 0.9, 372, { '.mp4': 1 }, [
        file('capture-2026-02-14.mp4', 9.1),
        file('screen-recording-2026-01-08.mp4', 3.4),
        ...series((n) => `clip-${two(n)}.mp4`, 24, 11.4),
      ]),
      folder('Documents', 3.1, 20816, { '.pdf': 0.5, '.docx': 0.3, '.xlsx': 0.2 }, [
        file('archive-2025.zip', 3.9),
        folder('Scans', 1.2, 640, { '.pdf': 1 }, series((n) => `scan-${two(n)}.pdf`, 14, 3.6)),
        folder('Projects', 2.6, 8104, { '.psd': 0.6, '.png': 0.4 }, series((n) => `poster-${two(n)}.psd`, 9, 4.3)),
      ]),
      folder('Downloads', 1.1, 1890, { '.exe': 0.4, '.zip': 0.4, '.pdf': 0.2 }, [
        file('ubuntu-24.04.iso', 5.1),
        file('windows-insider.iso', 2.4),
        ...series((n) => `installer-${two(n)}.exe`, 10, 3.2),
        ...series((n) => `download-${two(n)}.zip`, 8, 2.4),
      ]),
      folder('Pictures', 0.6, 733, { '.jpg': 1 }, [
        folder('2024', 2.9, 5100, { '.jpg': 0.8, '.heic': 0.2 }),
        folder('2025', 3.8, 6900, { '.jpg': 0.7, '.heic': 0.3 }),
        parent('Raw', series((n) => `IMG_${1200 + n}.CR3`, 16, 2.1)),
      ]),
      folder('Desktop', 1.4, 214, { '.png': 0.5, '.zip': 0.5 }),
    ]),
    folder('Public', 0.3, 38, { '.lnk': 1 }),
  ]),
  parent('Windows', [
    folder('Installer', 9.4, 2240, { '.msp': 0.7, '.msi': 0.3 }, [
      file('c8f1e0a2.msi', 1.5),
      ...series((n) => `${(0x1a2b3 * n).toString(16)}.msp`, 34, 14.2),
    ]),
    folder('WinSxS', 9.7, 214880, { '.dll': 0.55, '.exe': 0.15, '.mui': 0.1, '': 0.2 }),
    folder('System32', 5.3, 61204, { '.dll': 0.6, '.exe': 0.15, '.mui': 0.05, '.dat': 0.2 }, [
      folder('DriverStore', 2.6, 10000, { '.sys': 0.4, '.dll': 0.5, '.inf': 0.1 }),
    ]),
    folder('SoftwareDistribution', 2.6, 9120, { '.cab': 0.6, '.esd': 0.4 }),
    folder('Fonts', 0.9, 1376, { '.ttf': 0.9, '.fon': 0.1 }),
  ]),
  parent('Program Files (x86)', [
    folder('Steam', 0.8, 2802, PROGRAM, [
      parent('steamapps', [
        parent('common', [
          folder('Harbor Tycoon', 1.4, 5210, PROGRAM, series((n) => `pak${two(n)}.pak`, 12, 15.6)),
          folder('Night Rally', 0.9, 3120, PROGRAM, [
            ...series((n) => `track${two(n)}.pak`, 9, 8.8),
            ...series((n) => `intro-${n}.webm`, 4, 1.7),
          ]),
          folder('Pixel Farm', 0.7, 1904, PROGRAM, [file('data.pak', 2.2)]),
          folder('Deep Signal', 1.1, 2204, PROGRAM, series((n) => `sound${two(n)}.wav`, 12, 3.1)),
        ]),
      ]),
    ]),
    folder('Microsoft Visual Studio', 6.1, 21044, { '.dll': 0.5, '.lib': 0.3, '.pdb': 0.2 }, [
      folder('Shared', 3.7, 9120, { '.lib': 0.6, '.dll': 0.4 }),
    ]),
    folder('Common Files', 4.6, 6431, PROGRAM),
  ]),
  parent('Program Files', [
    folder('Example Suite', 5.2, 31240, PROGRAM, [parent('resources', [file('models.bin', 2.9)])]),
    folder('dotnet', 6.1, 28410, { '.dll': 0.8, '.xml': 0.2 }),
    folder('Common Files', 8.2, 28562, PROGRAM),
  ]),
  folder('ProgramData', 5.4, 42816, { '.cab': 0.3, '.exe': 0.4, '': 0.3 }, series((n) => `package-${two(n)}.msi`, 9, 6.5)),
  folder('dev', 0.4, 214, { '.md': 1 }, [
    folder('website', 2.9, 71000, WEB),
    folder('engine', 1.7, 19000, { '.obj': 0.5, '.pdb': 0.3, '.cpp': 0.1, '.h': 0.1 }, series((n) => `build-${n}.pdb`, 5, 2.2)),
  ]),
  folder('$Recycle.Bin', 0.6, 312, { '.zip': 1 }, series((n) => `$R${(0x7f3a1 * n).toString(36).toUpperCase()}.mp4`, 6, 5.4)),
  folder('$WINDOWS.~BT', 0.4, 7203, { '.dll': 1 }, [file('install.esd', 2.6)]),
  folder('Recovery', 0.3, 12, { '.wim': 1 }),
  file('hiberfil.sys', 6.4),
  file('pagefile.sys', 5.8),
]);

const folders = new Map<string, FolderStat>();
const files: FileStat[] = [];
const map: TreemapItem[] = [];
const extensions = new Map<string, ExtStat>();
const listings = new Map<string, { folders: FolderStat[]; files: FileStat[] }>();

const TOTAL = measure(DRIVE, 'C:\\', -1);

/** The engine keeps the smaller files of a folder out of the treemap too. */
const CUTOFF = 1 / 40_000;

function count(extension: string, bytes: number, allocatedBytes: number, fileCount: number) {
  const name = extension.toLowerCase() || '<no extension>';
  const sum = extensions.get(name) ?? { extension: name, bytes: 0, allocatedBytes: 0, fileCount: 0 };
  sum.bytes += bytes;
  sum.allocatedBytes += allocatedBytes;
  sum.fileCount += fileCount;
  extensions.set(name, sum);
}

function measure(entry: Folder, path: string, parentIndex: number): FolderStat {
  const total: FolderStat = {
    path,
    bytes: gb(entry.rest.size),
    allocatedBytes: onDisk(entry.rest.size),
    fileCount: entry.rest.files,
    measured: true,
  };
  const index = map.length;
  const item: TreemapItem = { parent: parentIndex, kind: 'folder', name: entry.name, bytes: 0, allocatedBytes: 0, fileCount: 0 };
  map.push(item);

  for (const [name, part] of Object.entries(entry.rest.types)) {
    const size = entry.rest.size * part;
    const group = {
      name,
      bytes: gb(size),
      allocatedBytes: onDisk(size),
      fileCount: Math.max(1, Math.round(entry.rest.files * part)),
    };
    map.push({ parent: index, kind: 'group', ...group });
    count(name, group.bytes, group.allocatedBytes, group.fileCount);
  }
  const listing: { folders: FolderStat[]; files: FileStat[] } = { folders: [], files: [] };

  for (const child of entry.children) {
    const childPath = (path.endsWith('\\') ? path : path + '\\') + child.name;
    if ('children' in child) {
      const stat = measure(child, childPath, index);
      listing.folders.push(stat);
      total.bytes += stat.bytes;
      total.allocatedBytes += stat.allocatedBytes;
      total.fileCount += stat.fileCount;
    } else {
      const stat = { path: childPath, bytes: gb(child.size), allocatedBytes: onDisk(child.size) };
      listing.files.push(stat);
      files.push(stat);
      map.push({ parent: index, kind: 'file', name: child.name, bytes: stat.bytes, allocatedBytes: stat.allocatedBytes, fileCount: 1 });
      count(child.name.includes('.') ? child.name.slice(child.name.lastIndexOf('.')) : '', stat.bytes, stat.allocatedBytes, 1);
      total.bytes += stat.bytes;
      total.allocatedBytes += stat.allocatedBytes;
      total.fileCount += 1;
    }
  }

  Object.assign(item, { bytes: total.bytes, allocatedBytes: total.allocatedBytes, fileCount: total.fileCount });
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

/** The sample's treemap, without what the engine would find too small to send. */
export function demoTreemap(): TreemapItem[] {
  const kept = new Map<number, number>([[-1, -1]]);
  const items: TreemapItem[] = [];
  map.forEach((item, i) => {
    const at = kept.get(item.parent);
    if (at === undefined || item.allocatedBytes < TOTAL.allocatedBytes * CUTOFF) return;
    kept.set(i, items.length);
    items.push({ ...item, parent: at });
  });
  return items;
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
  const rootKey = pathKey(TOTAL.path);
  const capacity = gb(466);

  return {
    scanId: 'demo',
    drives: [
      // Slightly more is used than the scan attributes to files, as on any real
      // volume. A scan total above the used space would contradict itself.
      {
        root: 'C:\\',
        label: 'Sample System',
        totalBytes: capacity,
        freeBytes: capacity - TOTAL.allocatedBytes - gb(3.6),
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
    byExtension: [...extensions.values()].sort((a, b) => b.bytes - a.bytes).slice(0, 50),
    largestFiles: [...files].sort((a, b) => b.bytes - a.bytes).slice(0, 500),
    treemap: demoTreemap(),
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
