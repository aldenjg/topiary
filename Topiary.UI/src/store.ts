import { create } from 'zustand';
import type { ScanState, ToWebMessage } from './types';
import { addMessageListener, hasBridge, postMessage } from './utils';

interface AppStore extends ScanState {
  // Actions
  startScan: (path: string, excludes?: string[]) => void;
  cancelScan: () => void;
  openPath: (path: string) => void;
  requestDrives: () => void;
  requestApiKeyStatus: () => void;
  browseForFolder: () => void;
  dismissError: () => void;
  reset: () => void;
  generateAIInsights: () => void;
  setApiKey: (apiKey: string) => void;
  clearApiKey: () => void;

  // Internal update methods
  handleMessage: (message: ToWebMessage) => void;
}

export const useStore = create<AppStore>((set, get) => ({
  // Initial state
  isScanning: false,
  hasResults: false,
  currentPath: '',
  scanEngine: '',
  drives: [],
  progress: {
    filesScanned: 0,
    dirsScanned: 0,
    bytesTotal: 0,
    filesPerSec: 0,
  },
  topFolders: [],
  byExtension: [],
  error: null,
  elapsedMs: 0,
  aiInsights: [],
  aiStatus: 'idle',
  aiError: null,
  hasApiKey: null,
  apiKeySource: null,

  // Actions
  startScan: (path: string, excludes: string[] = []) => {
    if (!hasBridge()) {
      // Browser preview has no scan engine — a real scan can never progress
      // here. Show the sample dataset instead of an eternal "Scanning…" state.
      set(demoSnapshot());
      return;
    }

    set({
      isScanning: true,
      hasResults: false,
      currentPath: path,
      error: null,
      progress: {
        filesScanned: 0,
        dirsScanned: 0,
        bytesTotal: 0,
        filesPerSec: 0,
      },
      topFolders: [],
      byExtension: [],
      elapsedMs: 0,
      aiInsights: [],
      aiStatus: 'idle',
      aiError: null,
    });

    postMessage({
      type: 'StartScan',
      path,
      excludes,
    });
  },

  cancelScan: () => {
    set({ isScanning: false, error: null });
    postMessage({ type: 'CancelScan' });
  },

  openPath: (path: string) => {
    postMessage({ type: 'OpenPath', path });
  },

  requestDrives: () => {
    postMessage({ type: 'GetDrives' });
  },

  requestApiKeyStatus: () => {
    postMessage({ type: 'GetApiKeyStatus' });
  },

  browseForFolder: () => {
    // Host shows a native folder dialog and answers with FolderPicked.
    postMessage({ type: 'BrowseForFolder' });
  },

  dismissError: () => {
    set({ error: null });
  },

  reset: () => {
    set({
      isScanning: false,
      hasResults: false,
      currentPath: '',
      scanEngine: '',
      error: null,
      elapsedMs: 0,
      topFolders: [],
      byExtension: [],
      aiInsights: [],
      aiStatus: 'idle',
      aiError: null,
      progress: { filesScanned: 0, dirsScanned: 0, bytesTotal: 0, filesPerSec: 0 },
    });
    postMessage({ type: 'GetDrives' }); // refresh free-space numbers
  },

  generateAIInsights: () => {
    set({ aiStatus: 'loading', aiError: null });
    postMessage({ type: 'GenerateAIInsights' });
  },

  setApiKey: (apiKey: string) => {
    // The host stores the key and answers with ApiKeyStatus. If the insights
    // panel is currently waiting on a key, that reply resumes generation.
    postMessage({ type: 'SetApiKey', apiKey });
  },

  clearApiKey: () => {
    // A blank key removes the stored one; host confirms via ApiKeyStatus.
    postMessage({ type: 'SetApiKey', apiKey: '' });
  },

  // Message handler
  handleMessage: (message: ToWebMessage) => {
    switch (message.type) {
      case 'ScanStarted':
        set({ isScanning: true, currentPath: message.path, scanEngine: message.engine, error: null });
        break;

      case 'ScanProgress':
        set(() => ({
          progress: {
            filesScanned: message.filesScanned,
            dirsScanned: message.dirsScanned,
            bytesTotal: message.bytesTotal,
            filesPerSec: message.filesPerSec,
          },
        }));
        break;

      case 'ScanBatch':
        set({
          topFolders: message.topFolders,
          byExtension: message.byExtension,
        });
        break;

      case 'ScanComplete':
        set({
          isScanning: false,
          hasResults: true,
          elapsedMs: message.elapsedMs,
        });
        break;

      case 'ScanError':
        set({
          isScanning: false,
          error: message.message,
        });
        break;

      case 'Drives':
        set({ drives: message.drives });
        break;

      case 'AIInsights':
        // Terminal states only — the panel never falls back to 'idle', which is
        // what previously caused the auto-generate effect to retry in a loop.
        set({
          aiInsights: message.insights,
          aiStatus: message.status === 'ok' ? 'done' : message.status,
          aiError: message.error ?? null,
        });
        break;

      case 'ApiKeyStatus': {
        const { hasResults, isScanning, aiStatus } = get();
        set({ hasApiKey: message.hasKey, apiKeySource: message.source });
        // A key arriving while the insights panel is waiting for one resumes
        // generation. A key saved before any scan just sits ready — the panel's
        // auto-generate effect picks it up after the next scan completes.
        if (message.hasKey && hasResults && !isScanning && aiStatus === 'unavailable') {
          get().generateAIInsights();
        }
        break;
      }

      case 'FolderPicked':
        // Native dialog result; null means the user cancelled.
        if (message.path) get().startScan(message.path);
        break;
    }
  },
}));

// Set up message listener when store is created
addMessageListener((message: ToWebMessage) => {
  useStore.getState().handleMessage(message);
});

// -----------------------------------------------------------------------
// Browser demo mode: `npm run dev` + open /?demo to preview the UI with
// realistic SAMPLE data when no WebView2 bridge exists. Never active in
// the app — the desktop app always has the bridge and shows real drives.
// -----------------------------------------------------------------------
function demoSnapshot(): Partial<ScanState> {
  const gb = (n: number) => Math.round(n * 1024 * 1024 * 1024);
  return {
    drives: [
      { root: 'C:\\', label: 'Sample System', totalBytes: gb(466), freeBytes: gb(81), format: 'NTFS' },
      { root: 'D:\\', label: 'Sample Data', totalBytes: gb(931), freeBytes: gb(412), format: 'NTFS' },
    ],
    isScanning: false,
    hasResults: true,
    currentPath: 'C:\\',
    scanEngine: 'MFT fast scan',
    elapsedMs: 4213,
    progress: { filesScanned: 1599616, dirsScanned: 412223, bytesTotal: gb(385.2), filesPerSec: 379_500 },
    topFolders: [
      { path: 'C:\\Users\\Alden\\AppData\\Local', bytes: gb(98.9), fileCount: 330793 },
      { path: 'C:\\Windows', bytes: gb(59.6), fileCount: 320871 },
      { path: 'C:\\Program Files (x86)', bytes: gb(55.6), fileCount: 67277 },
      { path: 'C:\\Windows\\Installer', bytes: gb(38.1), fileCount: 2292 },
      { path: 'C:\\Users\\Alden\\AppData\\Roaming', bytes: gb(31.3), fileCount: 95060 },
      { path: 'C:\\Users\\Alden\\Videos', bytes: gb(24.8), fileCount: 412 },
      { path: 'C:\\Program Files', bytes: gb(22.4), fileCount: 88213 },
      { path: 'C:\\Users\\Alden\\Documents', bytes: gb(18.7), fileCount: 20817 },
      { path: 'C:\\Users\\Alden\\Downloads', bytes: gb(14.2), fileCount: 1932 },
      { path: 'C:\\ProgramData', bytes: gb(11.9), fileCount: 42816 },
      { path: 'C:\\Users\\Alden\\Pictures', bytes: gb(9.4), fileCount: 12733 },
      { path: 'C:\\dev', bytes: gb(7.2), fileCount: 96214 },
    ],
    byExtension: [
      { extension: '.dll', bytes: gb(42.8), fileCount: 85230 },
      { extension: '.msp', bytes: gb(34.6), fileCount: 172 },
      { extension: '.vhdx', bytes: gb(33.1), fileCount: 7 },
      { extension: '<no extension>', bytes: gb(24.4), fileCount: 146104 },
      { extension: '.exe', bytes: gb(22.8), fileCount: 9636 },
      { extension: '.mp4', bytes: gb(21.3), fileCount: 355 },
      { extension: '.pak', bytes: gb(14.9), fileCount: 501 },
      { extension: '.jpg', bytes: gb(8.6), fileCount: 10412 },
      { extension: '.pdb', bytes: gb(7.7), fileCount: 3120 },
      { extension: '.json', bytes: gb(5.2), fileCount: 210044 },
      { extension: '.msi', bytes: gb(4.9), fileCount: 388 },
      { extension: '.mp3', bytes: gb(4.1), fileCount: 2210 },
      { extension: '.pdf', bytes: gb(3.8), fileCount: 1650 },
      { extension: '.zip', bytes: gb(3.3), fileCount: 913 },
      { extension: '.png', bytes: gb(2.9), fileCount: 44120 },
    ],
    hasApiKey: true,
    apiKeySource: 'stored',
    aiStatus: 'done',
    aiInsights: [
      {
        title: 'Windows Installer cache is unusually large',
        description: 'C:\\Windows\\Installer holds 38 GB of .msp/.msi patch files — 8% of everything scanned. Orphaned patches from superseded updates are safe to remove.',
        category: 'system',
        potentialSavingsGB: 20,
        priority: 'high',
        action: 'Run PatchCleaner to detect and remove orphaned .msi/.msp patch files.',
        path: 'C:\\Windows\\Installer',
      },
      {
        title: 'Virtual disk images take 33 GB',
        description: 'Seven .vhdx files (likely WSL or Docker) account for 33 GB. Virtual disks grow but never shrink on their own.',
        category: 'development',
        potentialSavingsGB: 15,
        priority: 'medium',
        action: 'Compact WSL disks with "wsl --manage <distro> --set-sparse true" or Docker Desktop\'s "Clean / Purge data".',
        path: null,
      },
      {
        title: 'Large video collection in user profile',
        description: '21 GB of .mp4 files sit in Videos. With only 17% drive space free, cold media is the fastest big win.',
        category: 'media',
        potentialSavingsGB: 21,
        priority: 'low',
        action: 'Archive videos you rarely open to an external drive or cloud storage.',
        path: 'C:\\Users\\Alden\\Videos',
      },
    ],
  };
}

if (!hasBridge() && typeof window !== 'undefined') {
  // Expose the store for browser-devtools poking during UI development
  (window as unknown as { __store?: typeof useStore }).__store = useStore;

  if (window.location.search.includes('demo')) {
    useStore.setState(demoSnapshot());
  }
}
