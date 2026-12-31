// Message types matching the C# definitions in Topiary.Desktop/Messages.cs.


export type FromWebMessage =
  | { type: "StartScan"; path: string; excludes: string[] }
  | { type: "CancelScan"; scanId: string | null }
  | { type: "OpenPath"; path: string }
  | { type: "DrillDown"; path: string; scanId: string | null; requestId: string }
  | { type: "GetTreemap"; scanId: string; requestId: string }
  | { type: "GetDrives" }
  | { type: "GenerateAIInsights"; scanId: string | null; requestId: string }
  | { type: "GetAIPreview"; scanId: string | null }
  | { type: "SetAIConsent"; enabled: boolean }
  | { type: "SetApiKey"; apiKey: string }
  | { type: "GetApiKeyStatus" }
  | { type: "BrowseForFolder" }
  | { type: "GetAppInfo" }
  | { type: "ExportDiagnostics" }
  | { type: "PrepareRecycle"; path: string; scanId: string; requestId: string }
  /** No path: it can only confirm what the host already checked under this id. */
  | { type: "ConfirmRecycle"; requestId: string }
  | { type: "CancelRecycle"; requestId: string }
  | { type: "OpenRecycleBin" };

export type ToWebMessage =
  | { type: "ScanStarted"; scanId: string; path: string; engine: string; engineDetail: string }
  | {
      type: "ScanProgress";
      scanId: string;
      filesScanned: number;
      dirsScanned: number;
      bytesTotal: number;
      allocatedBytesTotal: number;
      filesPerSec: number;
    }
  | {
      type: "ScanBatch";
      scanId: string;
      topFolders: FolderStat[];
      byExtension: ExtStat[];
      largestFiles: FileStat[];
      coverage: Coverage;
      timestamp: string;
    }
  | { type: "ScanComplete"; scanId: string; elapsedMs: number; coverage: Coverage }
  /**
   * `terminal` separates "the scan stopped here" from a notice raised while it
   * continues (falling back to the standard scan, a setting that failed to save).
   * Treating every error as terminal — or none of them — leaves the UI claiming a
   * scan is still running when it is not.
   */
  | { type: "ScanError"; message: string; scanId: string | null; terminal: boolean }
  | { type: "Drives"; drives: DriveInfo[] }
  | {
      type: "DirectoryListing";
      scanId: string;
      requestId: string;
      path: string;
      parentPath: string | null;
      folders: FolderStat[];
      files: FileStat[];
      directFileBytes: number;
      truncatedEntries: number;
      error: string | null;
    }
  | { type: "Treemap"; scanId: string; requestId: string; nodes: TreemapItem[] }
  | {
      type: "AIInsights";
      status: AIInsightStatus;
      insights: AIInsight[];
      error: string | null;
      scanId: string | null;
      requestId: string | null;
    }
  | { type: "AIPreview"; scanId: string; endpoint: string; model: string; payload: string }
  | { type: "AIConsentStatus"; enabled: boolean }
  | { type: "ApiKeyStatus"; hasKey: boolean; source: ApiKeySource }
  | { type: "FolderPicked"; path: string | null }
  | { type: "AppInfo"; version: string; isElevated: boolean; webView2Version: string }
  | { type: "DiagnosticsExported"; path: string | null; error: string | null }
  | ({ type: "RecyclePrepared"; requestId: string; path: string; refusal: string | null } & RecycleItem)
  | { type: "RecycleFinished"; requestId: string; path: string; error: string | null };

/**
 * Which number the UI treats as "the size".
 *
 * `logical` is the file's length (Explorer's "Size"). `allocated` is the space the
 * volume actually gave it (Explorer's "Size on disk") — smaller for sparse,
 * compressed and cloud-placeholder files, larger for everything else because of
 * cluster rounding. Only `allocated` can be compared against free space.
 */
export type SizeBasis = "logical" | "allocated";

export interface FolderStat {
  path: string;
  bytes: number;
  allocatedBytes: number;
  fileCount: number;
  /**
   * False when the scan never reached this folder — excluded, unreadable, outside
   * the scan root, or created since. Its zeros mean "unknown", not "empty", and
   * must never be rendered as a size.
   */
  measured: boolean;
}

export interface ExtStat {
  extension: string;
  bytes: number;
  allocatedBytes: number;
  fileCount: number;
}

export interface FileStat {
  path: string;
  bytes: number;
  allocatedBytes: number;
}

/** What the scan did and did not cover, so results can be labelled honestly. */
export interface Coverage {
  excludedBytes: number;
  excludedFiles: number;
  excludedDirectories: number;
  unreadableDirectories: number;
  skippedReparsePoints: number;
  deduplicatedHardLinks: number;
  deduplicatedBytes: number;
  excludedRoots: string[];
  unreadableSamples: string[];
  countsHardLinksOnce: boolean;
  allocatedSizeMeasured: boolean;
  isComplete: boolean;
  /**
   * Space the filesystem spends on its own structures ($MFT, $LogFile, the change
   * journal). Real occupied space that belongs to no visible file, so it explains
   * part of the gap between the scan total and what Windows calls used. Zero for
   * the standard walk, which cannot see inside the filesystem.
   */
  filesystemMetadataBytes: number;
}

export interface DriveInfo {
  root: string;
  label: string;
  totalBytes: number;
  freeBytes: number;
  format: string;
}

export interface AppInfo {
  version: string;
  isElevated: boolean;
  webView2Version: string;
}

/** One loaded level of the folder tree. */
export interface DirectoryView {
  path: string;
  folders: FolderStat[];
  files: FileStat[];
  truncatedEntries: number;
  error: string | null;
  loading: boolean;
}

/** One area of the treemap, as the host lists them: each after the folder that holds it. */
export interface TreemapItem {
  /** Index of that folder in the same list; -1 for the scanned folder. */
  parent: number;
  /** `group` is the files of one extension in one folder that are too small to show alone. */
  kind: "folder" | "file" | "group";
  /** One path segment, or an extension for a group. */
  name: string;
  bytes: number;
  allocatedBytes: number;
  fileCount: number;
}

/** The tabs of the main window. */
export type View = "folders" | "files" | "types" | "suggestions";

/** Result status reported by the host. */
export type AIInsightStatus = "ok" | "unavailable" | "error" | "consent-required";

/** Where the host's active OpenAI key comes from. Saved-in-app keys beat the env var. */
export type ApiKeySource = "stored" | "environment" | "none";

/** UI-side lifecycle of the insights panel. Generation is never automatic. */
export type AIPanelStatus = "idle" | "loading" | "done" | "unavailable" | "error" | "consent-required";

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

/** Exactly what would be transmitted, shown before anything is sent. */
export interface AIPreview {
  endpoint: string;
  model: string;
  payload: string;
}

/** What a deletion would involve, measured when it was asked about. */
export interface RecycleItem {
  isDirectory: boolean;
  bytes: number;
  allocatedBytes: number;
  fileCount: number;
  warning: string | null;
}

/** One deletion, from asking about it to its outcome. */
export interface RecycleState {
  requestId: string;
  path: string;
  /** `refused`: Topiary would not try. `failed`: it tried, and the item is not in the bin. */
  phase: "checking" | "confirm" | "moving" | "refused" | "failed";
  item: RecycleItem | null;
  message: string | null;
}

export interface ScanState {
  appInfo: AppInfo | null;
  /** Identifies the active scan. Messages for any other scan are discarded. */
  scanId: string | null;
  isScanning: boolean;
  hasResults: boolean;
  currentPath: string;
  scanEngine: string;
  scanEngineDetail: string;
  drives: DriveInfo[];
  sizeBasis: SizeBasis;
  progress: {
    filesScanned: number;
    dirsScanned: number;
    bytesTotal: number;
    allocatedBytesTotal: number;
    filesPerSec: number;
  };
  coverage: Coverage | null;
  topFolders: FolderStat[];
  byExtension: ExtStat[];
  largestFiles: FileStat[];
  view: View;
  /** Levels of the folder tree read so far, by `pathKey`. */
  tree: Record<string, DirectoryView>;
  /** Folders open in the tree, by `pathKey`. */
  expanded: Record<string, boolean>;
  /** Null until asked for and answered. */
  treemap: TreemapItem[] | null;
  isTreemapShown: boolean;
  /** The selected path in each list. Kept apart so no action hits a row that is off screen. */
  selection: { folders: string | null; files: string | null };
  error: string | null;
  elapsedMs: number;
  aiInsights: AIInsight[];
  aiStatus: AIPanelStatus;
  aiError: string | null;
  aiConsent: boolean;
  aiPreview: AIPreview | null;
  /** Whether the host has an OpenAI key available; null until reported. */
  hasApiKey: boolean | null;
  /** Source of the active key; null until reported. */
  apiKeySource: ApiKeySource | null;
  diagnosticsPath: string | null;
  recycle: RecycleState | null;
  /** Paths moved to the Recycle Bin since this scan. The scan's totals still include them. */
  recycled: string[];
}
