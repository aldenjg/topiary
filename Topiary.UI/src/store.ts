import { create } from 'zustand';
import type { ScanState, ToWebMessage } from './types';
import { addMessageListener, postMessage } from './utils';

interface AppStore extends ScanState {
  // Actions
  startScan: (path: string, excludes?: string[]) => void;
  cancelScan: () => void;
  openPath: (path: string) => void;
  drillDown: (path: string) => void;
  generateAIInsights: () => void;

  // Internal update methods
  handleMessage: (message: ToWebMessage) => void;
}

export const useStore = create<AppStore>((set) => ({
  // Initial state
  isScanning: false,
  currentPath: '',
  scanEngine: '',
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
  isLoadingAIInsights: false,

  // Actions
  startScan: (path: string, excludes: string[] = []) => {
    set({
      isScanning: true,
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

  drillDown: (path: string) => {
    postMessage({ type: 'DrillDown', path });
  },

  generateAIInsights: () => {
    set({ isLoadingAIInsights: true });
    postMessage({ type: 'GenerateAIInsights' });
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
          elapsedMs: message.elapsedMs,
        });
        break;

      case 'ScanError':
        set({
          isScanning: false,
          error: message.message,
          isLoadingAIInsights: false,
        });
        break;

      case 'AIInsights':
        set({
          aiInsights: message.insights,
          isLoadingAIInsights: false,
        });
        break;
    }
  },
}));

// Set up message listener when store is created
addMessageListener((message: ToWebMessage) => {
  useStore.getState().handleMessage(message);
});