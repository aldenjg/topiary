// Message types matching the C# definitions

export type FromWebMessage =
  | { type: "StartScan"; path: string; excludes: string[] }
  | { type: "CancelScan" }
  | { type: "OpenPath"; path: string }
  | { type: "DrillDown"; path: string }
  | { type: "GetDrives" }
  | { type: "GenerateAIInsights" };

export type ToWebMessage =
  | { type: "ScanStarted"; path: string; engine: string }
  | { type: "ScanProgress"; filesScanned: number; dirsScanned: number; bytesTotal: number; filesPerSec: number }
  | { type: "ScanBatch"; topFolders: FolderStat[]; byExtension: ExtStat[]; timestamp: string }
  | { type: "ScanComplete"; elapsedMs: number }
  | { type: "ScanError"; message: string }
  | { type: "Drives"; drives: DriveInfo[] }
  | { type: "AIInsights"; insights: AIInsight[] };

export interface FolderStat {
  path: string;
  bytes: number;
  fileCount: number;
}

export interface ExtStat {
  extension: string;
  bytes: number;
  fileCount: number;
}

export interface DriveInfo {
  root: string;
  label: string;
  totalBytes: number;
  freeBytes: number;
  format: string;
}

export interface AIInsight {
  title: string;
  description: string;
  category: string;
  potentialSavingsGB: number;
  priority: string;
}

export interface ScanState {
  isScanning: boolean;
  hasResults: boolean;
  currentPath: string;
  scanEngine: string;
  drives: DriveInfo[];
  progress: {
    filesScanned: number;
    dirsScanned: number;
    bytesTotal: number;
    filesPerSec: number;
  };
  topFolders: FolderStat[];
  byExtension: ExtStat[];
  error: string | null;
  elapsedMs: number;
  aiInsights: AIInsight[];
  isLoadingAIInsights: boolean;
}
