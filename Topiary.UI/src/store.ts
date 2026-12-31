import { create } from 'zustand';
import { demoListing, demoRecycle, demoSnapshot, demoTreemap } from './demo';
import type { ScanState, SizeBasis, ToWebMessage, View } from './types';
import { addMessageListener, folderAbove, hasBridge, isWithin, pathKey, postMessage } from './utils';

interface AppStore extends ScanState {
  // Actions
  startScan: (path: string, excludes?: string[]) => void;
  cancelScan: () => void;
  openPath: (path: string) => void;
  setView: (view: View) => void;
  select: (list: keyof ScanState['selection'], path: string | null) => void;
  loadFolder: (path: string) => void;
  /** Opens or closes a folder in the tree; flips it when `open` is omitted. */
  toggleFolder: (path: string, open?: boolean) => void;
  /** Opens every folder above `path` and selects it in the tree. */
  revealInTree: (path: string) => void;
  showTreemap: (shown: boolean) => void;
  requestDrives: () => void;
  requestApiKeyStatus: () => void;
  requestAppInfo: () => void;
  browseForFolder: () => void;
  setSizeBasis: (basis: SizeBasis) => void;
  dismissError: () => void;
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
 * The latest request for each folder, by `pathKey`. Several can be open at once,
 * and one folder can be asked for twice (a refresh after a deletion), so an answer
 * counts only if it carries the id last issued for its folder.
 */
const pendingFolders = new Map<string, string>();

/** The one treemap being waited for. */
let pendingTreemapId: string | null = null;

const TREEMAP_SHOWN_KEY = 'treemap-shown';

const emptyTree = { treemap: null, tree: {}, expanded: {}, selection: { folders: null, files: null } };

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
  view: 'folders',
  ...emptyTree,
  isTreemapShown: localStorage.getItem(TREEMAP_SHOWN_KEY) !== 'false',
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
    pendingFolders.clear();
    pendingTreemapId = null;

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
      ...emptyTree,
      elapsedMs: 0,
      aiInsights: [],
      aiStatus: 'idle',
      aiError: null,
      aiPreview: null,
      recycle: null,
      recycled: [],
    });

    postMessage({ type: 'GetDrives' }); // free space may have changed since the last scan
    postMessage({ type: 'StartScan', path, excludes });
  },

  cancelScan: () => {
    set({ isScanning: false, error: null });
    postMessage({ type: 'CancelScan', scanId: get().scanId });
  },

  openPath: (path: string) => {
    postMessage({ type: 'OpenPath', path });
  },

  setView: (view: View) => set({ view }),

  select: (list, path) => set({ selection: { ...get().selection, [list]: path } }),

  loadFolder: (path: string) => {
    const { scanId, tree } = get();
    const key = pathKey(path);

    if (!hasBridge()) {
      set({ tree: { ...tree, [key]: demoListing(path) } });
      return;
    }

    const requestId = newRequestId();
    pendingFolders.set(key, requestId);
    // What is already listed stays up while it is read again.
    const known = tree[key] ?? { path, folders: [], files: [], truncatedEntries: 0 };
    set({ tree: { ...tree, [key]: { ...known, error: null, loading: true } } });
    postMessage({ type: 'DrillDown', path, scanId, requestId });
  },

  toggleFolder: (path: string, open?: boolean) => {
    const { hasResults, expanded, tree, selection } = get();
    if (!hasResults) return; // the host has no sizes to give until the scan ends

    const key = pathKey(path);
    const next = open ?? !expanded[key];
    if (next === Boolean(expanded[key])) return;

    set({
      expanded: { ...expanded, [key]: next },
      // Closing a folder over the selection moves it to the folder.
      selection:
        !next && selection.folders && isWithin(selection.folders, path)
          ? { ...selection, folders: path }
          : selection,
    });
    if (next && (!tree[key] || tree[key].error)) get().loadFolder(path);
  },

  revealInTree: (path: string) => {
    const { currentPath, hasResults, selection } = get();
    if (!hasResults || !isWithin(path, currentPath)) return;

    set({ view: 'folders', selection: { ...selection, folders: path } });
    for (let at = path; pathKey(at) !== pathKey(currentPath); ) {
      const above = folderAbove(at);
      if (above === at) break;
      get().toggleFolder(above, true);
      at = above;
    }
  },

  showTreemap: (shown: boolean) => {
    localStorage.setItem(TREEMAP_SHOWN_KEY, String(shown));
    set({ isTreemapShown: shown });
    if (shown) requestTreemap();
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
      get().handleMessage({ type: 'RecyclePrepared', requestId, path, ...demoRecycle(path) });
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
          selection: { ...state.selection, folders: state.currentPath },
        });
        get().toggleFolder(state.currentPath, true);
        if (state.isTreemapShown) requestTreemap();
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

      case 'DirectoryListing': {
        const asked = [...pendingFolders].find(([, requestId]) => requestId === message.requestId);
        if (!asked) return;
        const [key] = asked;
        pendingFolders.delete(key);
        const { path, folders, files, truncatedEntries, error } = message;
        set({ tree: { ...state.tree, [key]: { path, folders, files, truncatedEntries, error, loading: false } } });
        break;
      }

      case 'Treemap':
        if (message.requestId !== pendingTreemapId) return;
        pendingTreemapId = null;
        set({ treemap: message.nodes });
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
        const { recycle, selection } = state;
        if (recycle?.requestId !== message.requestId) return;
        if (message.error) {
          set({ recycle: { ...recycle, phase: 'failed', message: message.error } });
          break;
        }

        const gone = (item: { path: string }) => isWithin(item.path, message.path);
        const above = folderAbove(message.path);
        const isGone = (path: string | null) => path !== null && gone({ path });

        const tree: ScanState['tree'] = {};
        for (const [key, view] of Object.entries(state.tree)) {
          if (gone(view)) pendingFolders.delete(key);
          else
            tree[key] = {
              ...view,
              folders: view.folders.filter((f) => !gone(f)),
              files: view.files.filter((f) => !gone(f)),
            };
        }

        set({
          recycle: null,
          recycled: [...state.recycled, message.path],
          topFolders: state.topFolders.filter((f) => !gone(f)),
          largestFiles: state.largestFiles.filter((f) => !gone(f)),
          tree,
          expanded: Object.fromEntries(Object.entries(state.expanded).filter(([key]) => !isGone(key))),
          selection: {
            folders: isGone(selection.folders) ? above : selection.folders,
            files: isGone(selection.files) ? null : selection.files,
          },
        });

        // Read its folder again: something smaller may have been cut from the list.
        if (hasBridge() && tree[pathKey(above)]) get().loadFolder(above);
        break;
      }
    }
  },
}));

/** Asks for the treemap once per scan, and only if it is on screen: it costs directory reads. */
function requestTreemap() {
  const { scanId, hasResults, treemap } = useStore.getState();
  if (!scanId || !hasResults || treemap || pendingTreemapId) return;
  if (!hasBridge()) {
    useStore.setState({ treemap: demoTreemap() });
    return;
  }
  pendingTreemapId = newRequestId();
  postMessage({ type: 'GetTreemap', scanId, requestId: pendingTreemapId });
}

// Set up message listener when store is created
addMessageListener((message: ToWebMessage) => {
  useStore.getState().handleMessage(message);
});

if (!hasBridge() && typeof window !== 'undefined') {
  // Expose the store for browser-devtools poking during UI development
  (window as unknown as { __store?: typeof useStore }).__store = useStore;

  if (window.location.search.includes('demo')) {
    useStore.setState(demoSnapshot());
  }
}
