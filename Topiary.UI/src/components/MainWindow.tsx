import { useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { X } from 'lucide-react';
import { useStore } from '../store';
import { driveAccounting } from '../tree';
import type { View } from '../types';
import { cn } from '../utils';
import { DrivesView } from './DrivesView';
import { FilesView } from './FilesView';
import { FoldersView } from './FoldersView';
import { RecycleDialog } from './RecycleDialog';
import { RecycledNotice } from './RecycledNotice';
import { SettingsDialog } from './SettingsDialog';
import { StatusBar } from './StatusBar';
import { SuggestionsView } from './SuggestionsView';
import { Toolbar } from './Toolbar';
import { TypesView } from './TypesView';

const TABS: { view: View; label: string }[] = [
  { view: 'folders', label: 'Folders' },
  { view: 'files', label: 'Largest files' },
  { view: 'types', label: 'File types' },
  { view: 'suggestions', label: 'Suggestions' },
];

/** One window that never scrolls as a whole: only the list inside it does. */
export function MainWindow() {
  const { isScanning, hasResults, currentPath, drives, progress, error, dismissError, view } = useStore();
  const { requestDrives, requestApiKeyStatus, requestAppInfo } = useStore();
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [target, setTarget] = useState(currentPath);

  useEffect(() => {
    requestDrives();
    requestApiKeyStatus();
    requestAppInfo();
  }, [requestDrives, requestApiKeyStatus, requestAppInfo]);

  // The host may start a scan the toolbar did not (a picked folder), and it
  // decides how the path is spelled.
  useEffect(() => {
    if (currentPath) setTarget(currentPath);
  }, [currentPath]);

  const { drive } = driveAccounting({ currentPath, drives, progress });
  const expected = drive ? drive.totalBytes - drive.freeBytes : 0;

  return (
    <div className="flex h-full flex-col">
      <Toolbar target={target} onTarget={setTarget} onSettings={() => setSettingsOpen(true)} />

      {/* Progress is a real fraction or nothing: a folder's size is not known in advance. */}
      <div className="h-0.5 shrink-0 bg-hairline">
        {isScanning && expected > 0 && (
          <div
            className="h-full bg-accent"
            style={{ width: `${Math.min(1, progress.allocatedBytesTotal / expected) * 100}%` }}
          />
        )}
      </div>

      {error && (
        <div role="alert" className="flex shrink-0 items-center gap-3 border-b border-hairline bg-[#46302f] px-3 py-1.5">
          <span className="selectable flex-1">{error}</span>
          <button onClick={dismissError} aria-label="Dismiss" className="text-ink-secondary hover:text-ink">
            <X className="h-4 w-4" />
          </button>
        </div>
      )}
      <RecycledNotice />

      {isScanning || hasResults ? (
        <>
          <Tabs />
          <main className="relative min-h-0 flex-1">
            <Panel shown={view === 'folders'}><FoldersView /></Panel>
            <Panel shown={view === 'files'}><FilesView /></Panel>
            <Panel shown={view === 'types'}><TypesView /></Panel>
            <Panel shown={view === 'suggestions'}><SuggestionsView /></Panel>
          </main>
        </>
      ) : (
        <main className="min-h-0 flex-1">
          <DrivesView onTarget={setTarget} />
        </main>
      )}

      <StatusBar />
      <SettingsDialog open={settingsOpen} onClose={() => setSettingsOpen(false)} />
      <RecycleDialog />
    </div>
  );
}

/** Hidden rather than unmounted, so each tab keeps its scroll position, sort and filter. */
function Panel({ shown, children }: { shown: boolean; children: ReactNode }) {
  return (
    <div role="tabpanel" className={cn('absolute inset-0', !shown && 'invisible')}>
      {children}
    </div>
  );
}

function Tabs() {
  const view = useStore((s) => s.view);
  const setView = useStore((s) => s.setView);
  const hasResults = useStore((s) => s.hasResults);
  const openPath = useStore((s) => s.openPath);
  const requestRecycle = useStore((s) => s.requestRecycle);
  const revealInTree = useStore((s) => s.revealInTree);
  const isTreemapShown = useStore((s) => s.isTreemapShown);
  const showTreemap = useStore((s) => s.showTreemap);
  const path = useStore((s) => (s.view === 'folders' || s.view === 'files' ? s.selection[s.view] : null));

  return (
    <div className="flex h-8 shrink-0 items-end justify-between border-b border-hairline bg-surface px-2">
      <div role="tablist" className="flex">
        {TABS.map((tab) => (
          <button
            key={tab.view}
            role="tab"
            aria-selected={view === tab.view}
            onClick={() => setView(tab.view)}
            className={cn(
              '-mb-px h-[27px] border border-b-0 px-3 -outline-offset-2',
              view === tab.view
                ? 'border-hairline bg-plane text-ink'
                : 'border-transparent text-ink-secondary hover:text-ink',
            )}
          >
            {tab.label}
          </button>
        ))}
      </div>
      {(view === 'folders' || view === 'files') && (
        <div className="flex items-center self-center">
          {view === 'folders' && !isTreemapShown && (
            <button onClick={() => showTreemap(true)} className="btn btn-quiet h-6">
              Show treemap
            </button>
          )}
          {view === 'files' && (
            <button disabled={!path || !hasResults} onClick={() => revealInTree(path!)} className="btn btn-quiet h-6">
              Show in folder tree
            </button>
          )}
          <button disabled={!path} onClick={() => openPath(path!)} title="Ctrl+E" className="btn btn-quiet h-6">
            Show in Explorer
          </button>
          <button
            disabled={!path || !hasResults}
            onClick={() => requestRecycle(path!)}
            title="Delete"
            className="btn btn-quiet h-6"
          >
            Move to Recycle Bin…
          </button>
        </div>
      )}
    </div>
  );
}
