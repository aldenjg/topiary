import { useEffect, useState } from 'react';
import {
  AlertCircle,
  ArrowLeft,
  FlaskConical,
  FolderOpen,
  FolderSearch,
  HardDrive,
  Play,
  Settings,
  ShieldAlert,
  X,
  Zap,
} from 'lucide-react';
import { useStore } from '../store';
import { formatBytes, hasBridge } from '../utils';
import { StorageOverview } from './StorageOverview';
import { FolderList } from './FolderList';
import { FolderExplorer } from './FolderExplorer';
import { LargestFiles } from './LargestFiles';
import { TypeList } from './TypeList';
import { StatTiles } from './StatTiles';
import { AIInsights } from './AIInsights';
import { SettingsDialog } from './SettingsDialog';

export function Dashboard() {
  const {
    isScanning,
    hasResults,
    drives,
    error,
    explorer,
    startScan,
    requestDrives,
    requestApiKeyStatus,
    requestAppInfo,
    reset,
    dismissError,
  } = useStore();
  const [settingsOpen, setSettingsOpen] = useState(false);
  const showResults = isScanning || hasResults;

  useEffect(() => {
    requestDrives();
    requestApiKeyStatus();
    requestAppInfo();
  }, [requestDrives, requestApiKeyStatus, requestAppInfo]);

  return (
    <div className="min-h-screen">
      <header className="mx-auto flex max-w-5xl items-center justify-between px-6 py-5">
        <span className="text-lg font-semibold tracking-tight">Topiary</span>

        <div className="flex items-center gap-2">
          {!hasBridge() && (
            <div className="flex items-center gap-1.5 rounded-full border border-accent/40 bg-accent/10 px-3 py-1 text-xs text-ink-secondary">
              <FlaskConical className="h-3 w-3 text-accent" />
              Demo preview — sample data
            </div>
          )}
          {hasResults && !isScanning && (
            <button
              onClick={reset}
              className="flex items-center gap-1.5 rounded-full border border-hairline px-3 py-1 text-xs text-ink-secondary transition-colors hover:bg-raised"
            >
              <ArrowLeft className="h-3 w-3" />
              Back
            </button>
          )}
          <button
            onClick={() => setSettingsOpen(true)}
            aria-label="Settings"
            title="Settings"
            className="rounded-full border border-hairline p-1.5 text-ink-secondary transition-colors hover:bg-raised hover:text-ink"
          >
            <Settings className="h-3.5 w-3.5" />
          </button>
        </div>
      </header>

      <SettingsDialog open={settingsOpen} onClose={() => setSettingsOpen(false)} />

      <main className="mx-auto max-w-5xl space-y-4 px-6 pb-16">
        {error && (
          <div className="flex items-center gap-2.5 rounded-xl border border-critical/30 bg-critical/10 px-4 py-3 text-sm">
            <AlertCircle className="h-4 w-4 shrink-0 text-critical" />
            <span className="flex-1 text-ink-secondary">{error}</span>
            <button
              onClick={dismissError}
              aria-label="Dismiss error"
              className="rounded-md p-1 text-ink-muted transition-colors hover:text-ink"
            >
              <X className="h-3.5 w-3.5" />
            </button>
          </div>
        )}

        {showResults ? (
          <>
            <StorageOverview />
            {explorer && <FolderExplorer />}
            <div className="grid gap-4 lg:grid-cols-2">
              <FolderList />
              <LargestFiles />
            </div>
            <TypeList />
            <StatTiles />
            <AIInsights />
          </>
        ) : (
          <EmptyState drives={drives} onScan={startScan} />
        )}
      </main>
    </div>
  );
}

function EmptyState({
  drives,
  onScan,
}: {
  drives: ReturnType<typeof useStore.getState>['drives'];
  onScan: (path: string) => void;
}) {
  const browseForFolder = useStore((s) => s.browseForFolder);
  const [customPath, setCustomPath] = useState('');

  return (
    <div className="animate-rise flex flex-col items-center pt-14 text-center">
      <div className="flex h-14 w-14 items-center justify-center rounded-2xl bg-accent/15">
        <FolderSearch className="h-7 w-7 text-accent" />
      </div>
      <h1 className="mt-5 text-2xl font-semibold tracking-tight">What's taking up your space?</h1>

      {drives.length > 0 && (
        <div className="mt-8 grid w-full max-w-2xl gap-3 sm:grid-cols-2">
          {drives.map((drive) => {
            const used = drive.totalBytes - drive.freeBytes;
            const fraction = drive.totalBytes > 0 ? used / drive.totalBytes : 0;
            return (
              <button
                key={drive.root}
                onClick={() => onScan(drive.root)}
                className="group rounded-xl border border-hairline bg-surface p-4 text-left transition-colors hover:border-accent/40 hover:bg-raised"
              >
                <div className="flex items-center gap-3">
                  <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-lg bg-raised transition-colors group-hover:bg-baseline">
                    <HardDrive className="h-4.5 w-4.5 text-ink-secondary" />
                  </div>
                  <div className="min-w-0 flex-1">
                    <div className="truncate text-sm font-medium">
                      {drive.label || 'Local Disk'} ({drive.root.slice(0, 2)})
                    </div>
                    <div className="text-xs text-ink-muted">
                      {formatBytes(drive.freeBytes)} free of {formatBytes(drive.totalBytes)} · {drive.format}
                    </div>
                  </div>
                  <Play className="h-4 w-4 shrink-0 text-ink-muted opacity-0 transition-opacity group-hover:opacity-100" />
                </div>
                <div className="mt-3 h-1.5 w-full overflow-hidden rounded-full bg-raised">
                  <div
                    className="h-full rounded-full"
                    style={{
                      width: `${fraction * 100}%`,
                      backgroundColor: fraction > 0.9 ? 'var(--color-critical)' : 'var(--color-accent)',
                    }}
                  />
                </div>
              </button>
            );
          })}
        </div>
      )}

      <FastScanOption />

      <div className="mt-8 flex w-full max-w-md items-center gap-3 text-xs text-ink-muted">
        <div className="h-px flex-1 bg-hairline" />
        or scan a specific folder
        <div className="h-px flex-1 bg-hairline" />
      </div>

      <form
        className="mt-4 flex w-full max-w-md gap-2"
        onSubmit={(e) => {
          e.preventDefault();
          if (customPath.trim()) onScan(customPath.trim());
        }}
      >
        {hasBridge() && (
          <button
            type="button"
            onClick={browseForFolder}
            title="Browse for a folder"
            className="flex shrink-0 items-center gap-2 rounded-lg border border-hairline bg-surface px-3.5 py-2.5 text-sm text-ink-secondary transition-colors hover:border-accent/40 hover:bg-raised"
          >
            <FolderOpen className="h-3.5 w-3.5" />
            Browse…
          </button>
        )}
        <input
          type="text"
          value={customPath}
          onChange={(e) => setCustomPath(e.target.value)}
          placeholder="C:\Users\you\Downloads"
          className="min-w-0 flex-1 rounded-lg border border-hairline bg-surface px-3.5 py-2.5 text-sm placeholder:text-ink-muted focus:border-accent/60 focus:outline-none"
        />
        <button
          type="submit"
          disabled={!customPath.trim()}
          className="flex items-center gap-2 rounded-lg bg-accent px-4 py-2.5 text-sm font-medium text-white transition-opacity hover:opacity-90 disabled:opacity-40"
        >
          <Play className="h-3.5 w-3.5" />
          Scan
        </button>
      </form>
    </div>
  );
}

/**
 * The fast scan reads the NTFS master file table, which needs administrator
 * rights. Topiary never asks for elevation for itself, so choosing this prompts
 * Windows per scan and does the reading in a short-lived helper process. When the
 * user has deliberately started Topiary as administrator, the prompt is redundant
 * and the read happens in-process — the copy below reflects whichever is true.
 */
function FastScanOption() {
  const { appInfo, useFastScan, setUseFastScan } = useStore();
  if (!appInfo?.fastScanAvailable) return null;

  return (
    <label className="mt-6 flex max-w-lg cursor-pointer items-start gap-2.5 rounded-lg border border-hairline bg-surface px-4 py-3 text-left">
      <input
        type="checkbox"
        checked={useFastScan}
        onChange={(e) => setUseFastScan(e.target.checked)}
        className="mt-0.5 h-3.5 w-3.5 accent-[var(--color-accent)]"
      />
      <span className="text-xs">
        <span className="flex items-center gap-1.5 font-medium text-ink-secondary">
          <Zap className="h-3 w-3 text-accent" />
          Fast scan (reads the NTFS index directly)
        </span>
        {/* Not "whole drives in seconds": that is a measurement, and the MFT path
            has never been timed on a reference machine. State the mechanism, which
            is known, and let the reader infer the rest. */}
        <span className="mt-1 flex items-start gap-1.5 text-ink-muted">
          {appInfo.isElevated ? (
            <>Skips the per-folder round trip, so it is usually faster. This window is already running as
            administrator.</>
          ) : (
            <>
              <ShieldAlert className="mt-0.5 h-3 w-3 shrink-0" />
              Skips the per-folder round trip, so it is usually faster. Windows will ask for administrator
              permission each time; only a small helper process is elevated, never this window.
            </>
          )}
        </span>
        {/* Indented past the shield icon above, so both muted lines share a left edge.
            0.75rem of icon plus the 0.375rem flex gap. */}
        <span className={`mt-1 block text-ink-muted ${appInfo.isElevated ? '' : 'pl-[1.125rem]'}`}>
          Where security software blocks direct disk access, Topiary reads the disk itself instead, and falls back
          to the standard scan if that is blocked too.
        </span>
      </span>
    </label>
  );
}
