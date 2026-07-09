// Message types matching the C# definitions

export type FromWebMessage =
  | { type: "StartScan"; path: string; excludes: string[] }
  | { type: "CancelScan" }
  | { type: "OpenPath"; path: string }
  | { type: "DrillDown"; path: string }
  | { type: "GenerateAIInsights" };

export type ToWebMessage =
  | { type: "ScanStarted"; path: string; engine: string }
  | { type: "ScanProgress"; filesScanned: number; dirsScanned: number; bytesTotal: number; filesPerSec: number }
  | { type: "ScanBatch"; topFolders: FolderStat[]; byExtension: ExtStat[]; timestamp: string }
  | { type: "ScanComplete"; elapsedMs: number }
  | { type: "ScanError"; message: string }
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

export interface AIInsight {
  title: string;
  description: string;
  category: string;
  potentialSavingsGB: number;
  priority: string;
}

export interface ScanState {
  isScanning: boolean;
  currentPath: string;
  scanEngine: string;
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