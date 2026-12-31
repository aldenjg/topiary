import { create } from 'zustand';
import type { DirectoryView, RecycleItem, ScanState, SizeBasis, ToWebMessage } from './types';
import { addMessageListener, hasBridge, isWithin, parentPath, postMessage } from './utils';

interface AppStore extends ScanState {
  // Actions
  startScan: (path: string, excludes?: string[]) => void;
  cancelScan: () => void;
  openPath: (path: string) => void;
  drillDown: (path: string) => void;
  closeExplorer: () => void;
  requestDrives: () => void;
  requestApiKeyStatus: () => void;
  requestAppInfo: () => void;
  browseForFolder: () => void;
  setSizeBasis: (basis: SizeBasis) => void;
  dismissError: () => void;
  reset: () => void;
  generateAIInsights: () => void;
  requestAIPreview: () => void;
  setAIConsent: (enabled: boolean) => void;
  setApiKey: (apiKey: string) => void;
  clearApiKey: () => void;
  exportDiagnostics: () => void;
  requestRecycle: (path: string) => void;
  confirmRecycle: () => void;
  dismissRecycle: () => void;
  openRecycleBin: () => void;

  // Internal update method
  handleMessage: (message: ToWebMessage) => void;
}

const emptyProgress = {
  filesScanned: 0,
  dirsScanned: 0,
  bytesTotal: 0,
  allocatedBytesTotal: 0,
  filesPerSec: 0,
};

/**
 * The id of the AI request currently in flight. Answers carrying any other id
 * belong to a scan the user has already moved on from and are dropped.
 */
let pendingAiRequestId: string | null = null;

/**
 * The drill-down currently awaited. A scan id is not enough here: a user clicking
 * through folders issues many requests within one scan, and a slow answer to an
 * earlier click would otherwise replace the folder they are now looking at — or
 * reopen the panel after they closed it.
 */
let pendingDirectoryRequestId: string | null = null;

function newRequestId(): string {
  return Math.random().toString(36).slice(2) + Date.now().toString(36);
}

export const useStore = create<AppStore>((set, get) => ({
  // Initial state
  appInfo: null,
  scanId: null,
  isScanning: false,
  hasResults: false,
  currentPath: '',
  scanEngine: '',
  scanEngineDetail: '',
  drives: [],
  sizeBasis: 'allocated',
  progress: { ...emptyProgress },
  coverage: null,
  topFolders: [],
  byExtension: [],
  largestFiles: [],
  explorer: null,
  error: null,
  elapsedMs: 0,
  aiInsights: [],
  aiStatus: 'idle',
  aiError: null,
  aiConsent: false,
  aiPreview: null,
  hasApiKey: null,
  apiKeySource: null,
  diagnosticsPath: null,
  recycle: null,
  recycled: [],

  // Actions
  startScan: (path: string, excludes: string[] = []) => {
    if (!hasBridge()) {
      // Browser preview has no scan engine — a real scan can never progress
      // here. Show the sample dataset instead of an eternal "Scanning…" state.
      set(demoSnapshot());
      return;
    }

    pendingAiRequestId = null;
    pendingDirectoryRequestId = null;

    set({
      // Cleared until the host answers with ScanStarted, which assigns the id
      // that every later message for this scan has to carry.
      scanId: null,
      isScanning: true,
      hasResults: false,
      currentPath: path,
      error: null,
      progress: { ...emptyProgress },
      coverage: null,
      topFolders: [],
      byExtension: [],
      largestFiles: [],
      explorer: null,
      elapsedMs: 0,
      aiInsights: [],
      aiStatus: 'idle',
      aiError: null,
      aiPreview: null,
      recycle: null,
      recycled: [],
    });

    postMessage({ type: 'StartScan', path, excludes });
  },

  cancelScan: () => {
    set({ isScanning: false, error: null });
    postMessage({ type: 'CancelScan', scanId: get().scanId });
  },

  openPath: (path: string) => {
    postMessage({ type: 'OpenPath', path });
  },

  drillDown: (path: string) => {
    const { scanId, explorer } = get();

    if (!hasBridge()) {
      // Browser preview: there is no filesystem to read, so synthesize the level
      // from the sample data rather than leaving a spinner running forever.
      set({ explorer: demoListing(path, get()) });
      return;
    }

    const requestId = newRequestId();
    pendingDirectoryRequestId = requestId;

    set({
      explorer: {
        path,
        parentPath: explorer?.parentPath ?? null,
        folders: [],
        files: [],
        directFileBytes: 0,
        truncatedEntries: 0,
        error: null,
        loading: true,
      },
    });
    postMessage({ type: 'DrillDown', path, scanId, requestId });
  },

  closeExplorer: () => {
    // Forget the outstanding request too, so a late answer cannot reopen the panel.
    pendingDirectoryRequestId = null;
    set({ explorer: null });
  },

  requestDrives: () => postMessage({ type: 'GetDrives' }),
  requestApiKeyStatus: () => postMessage({ type: 'GetApiKeyStatus' }),
  requestAppInfo: () => postMessage({ type: 'GetAppInfo' }),

  browseForFolder: () => {
    // Host shows a native folder dialog and answers with FolderPicked.
    postMessage({ type: 'BrowseForFolder' });
  },

  setSizeBasis: (sizeBasis: SizeBasis) => set({ sizeBasis }),

  dismissError: () => set({ error: null }),

  reset: () => {
    pendingAiRequestId = null;
    pendingDirectoryRequestId = null;
    set({
      scanId: null,
      isScanning: false,
      hasResults: false,
      currentPath: '',
      scanEngine: '',
      scanEngineDetail: '',
      error: null,
      elapsedMs: 0,
      coverage: null,
      topFolders: [],
      byExtension: [],
      largestFiles: [],
      explorer: null,
      aiInsights: [],
      aiStatus: 'idle',
      aiError: null,
      aiPreview: null,
      recycle: null,
      recycled: [],
      progress: { ...emptyProgress },
    });
    postMessage({ type: 'GetDrives' }); // refresh free-space numbers
  },

  generateAIInsights: () => {
    const { scanId, aiConsent } = get();
    if (!aiConsent) {
      // Nothing is transmitted until the user has seen the payload and agreed.
      set({ aiStatus: 'consent-required' });
      return;
    }
    const requestId = newRequestId();
    pendingAiRequestId = requestId;
    set({ aiStatus: 'loading', aiError: null });
    postMessage({ type: 'GenerateAIInsights', scanId, requestId });
  },

  requestAIPreview: () => postMessage({ type: 'GetAIPreview', scanId: get().scanId }),

  setAIConsent: (enabled: boolean) => {
    postMessage({ type: 'SetAIConsent', enabled });
  },

  setApiKey: (apiKey: string) => {
    // The host stores the key and answers with ApiKeyStatus.
    postMessage({ type: 'SetApiKey', apiKey });
  },

  clearApiKey: () => {
    // A blank key removes the stored one; host confirms via ApiKeyStatus.
    postMessage({ type: 'SetApiKey', apiKey: '' });
  },

  exportDiagnostics: () => {
    set({ diagnosticsPath: null });
    postMessage({ type: 'ExportDiagnostics' });
  },

  requestRecycle: (path: string) => {
    const { scanId, hasResults, isScanning, recycle } = get();
    if (!scanId || !hasResults || isScanning || recycle) return;

    const requestId = newRequestId();
    set({ recycle: { requestId, path, phase: 'checking', item: null, message: null } });

    if (!hasBridge()) {
      get().handleMessage({ type: 'RecyclePrepared', requestId, path, ...demoRecycle(path, get()) });
      return;
    }
    postMessage({ type: 'PrepareRecycle', path, scanId, requestId });
  },

  confirmRecycle: () => {
    const { recycle } = get();
    if (recycle?.phase !== 'confirm') return;

    set({ recycle: { ...recycle, phase: 'moving' } });
    if (!hasBridge()) {
      get().handleMessage({ type: 'RecycleFinished', requestId: recycle.requestId, path: recycle.path, error: null });
      return;
    }
    postMessage({ type: 'ConfirmRecycle', requestId: recycle.requestId });
  },

  dismissRecycle: () => {
    const { recycle } = get();
    // Once confirmed it is happening; the dialog stays to say how it went.
    if (!recycle || recycle.phase === 'moving') return;
    set({ recycle: null });
    if (recycle.phase === 'checking' || recycle.phase === 'confirm') {
      postMessage({ type: 'CancelRecycle', requestId: recycle.requestId });
    }
  },

  openRecycleBin: () => postMessage({ type: 'OpenRecycleBin' }),

  // Message handler
  handleMessage: (message: ToWebMessage) => {
    const state = get();

    // Every scan-scoped message must belong to the scan currently on screen.
    // Without this a cancelled scan's last batch, or an AI answer for the
    // previous drive, lands in the results the user is now looking at.
    if ('scanId' in message && message.type !== 'ScanStarted') {
      if (message.scanId !== null && message.scanId !== state.scanId) return;
    }

    switch (message.type) {
      case 'ScanStarted':
        set({
          scanId: message.scanId,
          isScanning: true,
          currentPath: message.path,
          scanEngine: message.engine,
          scanEngineDetail: message.engineDetail,
          error: null,
        });
        break;

      case 'ScanProgress':
        set({
          progress: {
            filesScanned: message.filesScanned,
            dirsScanned: message.dirsScanned,
            bytesTotal: message.bytesTotal,
            allocatedBytesTotal: message.allocatedBytesTotal,
            filesPerSec: message.filesPerSec,
          },
        });
        break;

      case 'ScanBatch':
        set({
          topFolders: message.topFolders,
          byExtension: message.byExtension,
          largestFiles: message.largestFiles,
          coverage: message.coverage,
        });
        break;

      case 'ScanComplete':
        set({
          isScanning: false,
          hasResults: true,
          elapsedMs: message.elapsedMs,
          coverage: message.coverage,
        });
        break;

      case 'ScanError':
        // Only the host knows whether an error ended the scan. Guessing from the
        // scan id got this wrong in both directions: a real failure left the UI
        // spinning forever, and a "fell back to the standard scan" notice looked
        // like the scan had stopped.
        set({
          error: message.message,
          isScanning: message.terminal ? false : state.isScanning,
        });
        break;

      case 'Drives':
        set({ drives: message.drives });
        break;

      case 'DirectoryListing':
        if (message.requestId !== pendingDirectoryRequestId) return;
        pendingDirectoryRequestId = null;
        set({
          explorer: {
            path: message.path,
            parentPath: message.parentPath,
            folders: message.folders,
            files: message.files,
            directFileBytes: message.directFileBytes,
            truncatedEntries: message.truncatedEntries,
            error: message.error,
            loading: false,
          },
        });
        break;

      case 'AIInsights': {
        if (message.requestId !== null && message.requestId !== pendingAiRequestId) return;
        pendingAiRequestId = null;
        set({
          aiInsights: message.insights,
          aiStatus: message.status === 'ok' ? 'done' : message.status,
          aiError: message.error ?? null,
        });
        break;
      }

      case 'AIPreview':
        set({ aiPreview: { endpoint: message.endpoint, model: message.model, payload: message.payload } });
        break;

      case 'AIConsentStatus':
        set({ aiConsent: message.enabled });
        // Consent just granted while the panel was asking for it: continue.
        if (message.enabled && get().aiStatus === 'consent-required') {
          get().generateAIInsights();
          break;
        }
        // Withdrawn while a request was in flight. The host cancels and answers,
        // but the panel must not depend on that arriving to stop spinning.
        if (!message.enabled && get().aiStatus === 'loading') {
          pendingAiRequestId = null;
          set({ aiStatus: 'consent-required', aiError: null });
        }
        break;

      case 'ApiKeyStatus':
        set({ hasApiKey: message.hasKey, apiKeySource: message.source });
        break;

      case 'FolderPicked':
        // Native dialog result; null means the user cancelled.
        if (message.path) get().startScan(message.path);
        break;

      case 'AppInfo':
        set({
          appInfo: {
            version: message.version,
            isElevated: message.isElevated,
            webView2Version: message.webView2Version,
          },
        });
        break;

      case 'DiagnosticsExported':
        set({
          diagnosticsPath: message.path,
          error: message.error ? `Could not export diagnostics: ${message.error}` : state.error,
        });
        break;

      case 'RecyclePrepared': {
        const { recycle } = state;
        if (recycle?.requestId !== message.requestId || recycle.phase !== 'checking') return;
        const { isDirectory, bytes, allocatedBytes, fileCount, warning } = message;
        set({
          recycle: message.refusal
            ? { ...recycle, phase: 'refused', message: message.refusal }
            : { ...recycle, phase: 'confirm', item: { isDirectory, bytes, allocatedBytes, fileCount, warning } },
        });
        break;
      }

      case 'RecycleFinished': {
        const { recycle, explorer } = state;
        if (recycle?.requestId !== message.requestId) return;
        if (message.error) {
          set({ recycle: { ...recycle, phase: 'failed', message: message.error } });
          break;
        }

        const gone = (item: { path: string }) => isWithin(item.path, message.path);
        set({
          recycle: null,
          recycled: [...state.recycled, message.path],
          topFolders: state.topFolders.filter((f) => !gone(f)),
          largestFiles: state.largestFiles.filter((f) => !gone(f)),
        });

        if (explorer) {
          const parent = parentPath(message.path);
          const above = /^[A-Za-z]:$/.test(parent) ? parent + '\\' : parent;
          // Standing in a folder that has gone: step up. Looking at its parent: refresh.
          const isParent = isWithin(explorer.path, above) && isWithin(above, explorer.path);
          if (gone(explorer) || isParent) get().drillDown(above);
        }
        break;
      }
    }
  },
}));

// Set up message listener when store is created
addMessageListener((message: ToWebMessage) => {
  useStore.getState().handleMessage(message);
});

/** Builds one level of the sample tree for the browser preview. */
function demoListing(path: string, state: ScanState): DirectoryView {
  const prefix = path.endsWith('\\') ? path : path + '\\';
  const isChildOf = (candidate: string) => {
    if (!candidate.toLowerCase().startsWith(prefix.toLowerCase())) return false;
    return !candidate.slice(prefix.length).includes('\\');
  };

  const folders = state.topFolders.filter((f) => isChildOf(f.path));
  const files = state.largestFiles.filter((f) => isChildOf(f.path));
  const segments = path.replace(/[\\/]+$/, '').split('\\');

  return {
    path,
    parentPath: segments.length > 1 ? segments.slice(0, -1).join('\\') || segments[0] + '\\' : null,
    folders,
    files,
    directFileBytes: files.reduce((sum, f) => sum + f.bytes, 0),
    truncatedEntries: 0,
    error:
      folders.length === 0 && files.length === 0 ? 'The sample data does not go any deeper here.' : null,
    loading: false,
  };
}

/**
 * What the desktop app would answer, near enough to preview the dialog. The real
 * rules are RecycleGuard's, in the host, and only the host can delete anything.
 */
function demoRecycle(path: string, state: ScanState): RecycleItem & { refusal: string | null } {
  const folder = state.topFolders.find((f) => f.path === path);
  const file = state.largestFiles.find((f) => f.path === path);
  const isProtected =
    /^C:\\(Windows|Program|[^\\]+\.sys$)/i.test(path) ||
    /^C:\\Users\\you\\(AppData\\(Local|Roaming)|Videos|Documents|Downloads|Pictures)$/i.test(path);

  return {
    isDirectory: Boolean(folder),
    bytes: folder?.bytes ?? file?.bytes ?? 0,
    allocatedBytes: folder?.allocatedBytes ?? file?.allocatedBytes ?? 0,
    fileCount: folder?.fileCount ?? 1,
    warning: null,
    refusal: isProtected ? 'Windows or installed apps depend on this, so Topiary leaves it alone.' : null,
  };
}

// -----------------------------------------------------------------------
// Browser demo mode: `npm run dev` + open /?demo to preview the UI with
// realistic SAMPLE data when no WebView2 bridge exists. Never active in
// the app — the desktop app always has the bridge and shows real drives.
// -----------------------------------------------------------------------
export function demoSnapshot(): Partial<ScanState> {
  const gb = (n: number) => Math.round(n * 1024 * 1024 * 1024);
  const folder = (path: string, size: number, fileCount: number) => ({
    path,
    bytes: gb(size),
    allocatedBytes: Math.round(gb(size) * 1.01),
    fileCount,
    measured: true,
  });
  const ext = (extension: string, size: number, fileCount: number) => ({
    extension,
    bytes: gb(size),
    allocatedBytes: Math.round(gb(size) * 1.01),
    fileCount,
  });

  return {
    scanId: 'demo',
    drives: [
      // 385 GB used, of which the scan below attributes 381.4 GB to files. A demo
      // where the scan total exceeds the drive's used space cannot happen on a real
      // volume and makes the overview contradict itself.
      { root: 'C:\\', label: 'Sample System', totalBytes: gb(466), freeBytes: gb(81), format: 'NTFS' },
      { root: 'D:\\', label: 'Sample Data', totalBytes: gb(931), freeBytes: gb(412), format: 'NTFS' },
    ],
    isScanning: false,
    hasResults: true,
    currentPath: 'C:\\',
    scanEngine: 'Fast scan',
    scanEngineDetail: 'NTFS master file table, read by an elevated helper process',
    // The rate measured on the reference machine (docs/BENCHMARKS.md: 1,877,979
    // files in 12.3 s), applied to this file count. The README screenshot is taken
    // from this data, so a faster figure here would be a performance claim.
    elapsedMs: 10_500,
    progress: {
      filesScanned: 1599616,
      dirsScanned: 412223,
      bytesTotal: gb(378.1),
      allocatedBytesTotal: gb(381.4),
      filesPerSec: 152_300,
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
    topFolders: [
      folder('C:\\Users\\you\\AppData\\Local', 98.9, 330793),
      folder('C:\\Windows', 59.6, 320871),
      folder('C:\\Program Files (x86)', 55.6, 67277),
      folder('C:\\Windows\\Installer', 38.1, 2292),
      folder('C:\\Users\\you\\AppData\\Roaming', 31.3, 95060),
      folder('C:\\Users\\you\\Videos', 24.8, 412),
      folder('C:\\Program Files', 22.4, 88213),
      folder('C:\\Users\\you\\Documents', 18.7, 20817),
      folder('C:\\Users\\you\\Downloads', 14.2, 1932),
      folder('C:\\ProgramData', 11.9, 42816),
      folder('C:\\Users\\you\\Pictures', 9.4, 12733),
      folder('C:\\dev', 7.2, 96214),
    ],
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
    largestFiles: [
      { path: 'C:\\Users\\you\\AppData\\Local\\Docker\\wsl\\data\\ext4.vhdx', bytes: gb(18.4), allocatedBytes: gb(18.4) },
      { path: 'C:\\Users\\you\\Videos\\capture-2026-02-14.mp4', bytes: gb(9.1), allocatedBytes: gb(9.1) },
      { path: 'C:\\hiberfil.sys', bytes: gb(6.4), allocatedBytes: gb(6.4) },
      { path: 'C:\\pagefile.sys', bytes: gb(5.8), allocatedBytes: gb(5.8) },
      { path: 'C:\\Users\\you\\Downloads\\ubuntu-24.04.iso', bytes: gb(5.1), allocatedBytes: gb(5.1) },
      { path: 'C:\\Users\\you\\AppData\\Local\\GameStudio\\content\\assets.pak', bytes: gb(4.6), allocatedBytes: gb(4.6) },
      { path: 'C:\\Users\\you\\Documents\\archive-2025.zip', bytes: gb(3.9), allocatedBytes: gb(3.9) },
      { path: 'C:\\Users\\you\\Videos\\screen-recording-2026-01-08.mp4', bytes: gb(3.4), allocatedBytes: gb(3.4) },
      { path: 'C:\\Program Files\\Example Suite\\resources\\models.bin', bytes: gb(2.9), allocatedBytes: gb(2.9) },
      { path: 'C:\\Users\\you\\Downloads\\windows-insider.iso', bytes: gb(2.4), allocatedBytes: gb(2.4) },
      { path: 'C:\\Users\\you\\AppData\\Roaming\\Example\\cache.db', bytes: gb(1.9), allocatedBytes: gb(1.9) },
      { path: 'C:\\Windows\\Installer\\c8f1e0a2.msi', bytes: gb(1.5), allocatedBytes: gb(1.5) },
    ],
    hasApiKey: true,
    apiKeySource: 'stored',
    aiConsent: false,
    aiStatus: 'idle',
    aiInsights: [],
    appInfo: { version: '1.0.0', isElevated: false, webView2Version: 'demo' },
  };
}

if (!hasBridge() && typeof window !== 'undefined') {
  // Expose the store for browser-devtools poking during UI development
  (window as unknown as { __store?: typeof useStore }).__store = useStore;

  if (window.location.search.includes('demo')) {
    useStore.setState(demoSnapshot());
  }
}
