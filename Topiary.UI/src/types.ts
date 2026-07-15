// Message types matching the C# definitions

export type FromWebMessage =
  | { type: "StartScan"; path: string; excludes: string[] }
  | { type: "CancelScan" }
  | { type: "OpenPath"; path: string }
  | { type: "DrillDown"; path: string }
  | { type: "GetDrives" }
  | { type: "GenerateAIInsights" }
  | { type: "SetApiKey"; apiKey: string }
  | { type: "GetApiKeyStatus" }
  | { type: "BrowseForFolder" };

export type ToWebMessage =
  | { type: "ScanStarted"; path: string; engine: string }
  | { type: "ScanProgress"; filesScanned: number; dirsScanned: number; bytesTotal: number; filesPerSec: number }
  | { type: "ScanBatch"; topFolders: FolderStat[]; byExtension: ExtStat[]; timestamp: string }
  | { type: "ScanComplete"; elapsedMs: number }
  | { type: "ScanError"; message: string }
  | { type: "Drives"; drives: DriveInfo[] }
  | { type: "AIInsights"; status: AIInsightStatus; insights: AIInsight[]; error: string | null }
  | { type: "ApiKeyStatus"; hasKey: boolean; source: ApiKeySource }
  | { type: "FolderPicked"; path: string | null };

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

/** Result status reported by the host: distinguishes "no API key" from failure. */
export type AIInsightStatus = "ok" | "unavailable" | "error";

/** Where the host's active OpenAI key comes from. Saved-in-app keys beat the env var. */
export type ApiKeySource = "stored" | "environment" | "none";

/** UI-side lifecycle of the insights panel. Never returns to "idle" until a new scan. */
export type AIPanelStatus = "idle" | "loading" | "done" | "unavailable" | "error";

export interface AIInsight {
  title: string;
  description: string;
  category: string;
  potentialSavingsGB: number;
  priority: string;
  /** One imperative sentence with the concrete next step. */
  action: string;
  /** Folder path from the scan this insight refers to, openable in Explorer. */
  path: string | null;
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
  aiStatus: AIPanelStatus;
  aiError: string | null;
  /** Whether the host has an OpenAI key available; null until reported. */
  hasApiKey: boolean | null;
  /** Source of the active key; null until reported. */
  apiKeySource: ApiKeySource | null;
}
