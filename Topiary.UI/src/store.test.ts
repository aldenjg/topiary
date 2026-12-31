import { beforeEach, describe, expect, it } from 'vitest';
import { bridge } from './test/setup';
import { useStore } from './store';
import type { Coverage, ToWebMessage } from './types';
import { pathKey } from './utils';

const initialState = useStore.getState();

const coverage: Coverage = {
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
  filesystemMetadataBytes: 0,
};

function started(scanId: string): ToWebMessage {
  return { type: 'ScanStarted', scanId, path: 'C:\\', engine: 'Fast scan', engineDetail: 'MFT' };
}

function batch(scanId: string, bytes: number): ToWebMessage {
  return {
    type: 'ScanBatch',
    scanId,
    topFolders: [{ path: 'C:\\Windows', bytes, allocatedBytes: bytes, fileCount: 1, measured: true }],
    byExtension: [],
    largestFiles: [],
    coverage,
    timestamp: new Date().toISOString(),
  };
}

function progress(scanId: string, files: number): ToWebMessage {
  return {
    type: 'ScanProgress',
    scanId,
    filesScanned: files,
    dirsScanned: 1,
    bytesTotal: files * 10,
    allocatedBytesTotal: files * 12,
    filesPerSec: 100,
  };
}

function listing(scanId: string, requestId: string, path: string): ToWebMessage {
  return {
    type: 'DirectoryListing',
    scanId,
    requestId,
    path,
    parentPath: 'C:\\',
    folders: [],
    files: [],
    directFileBytes: 0,
    truncatedEntries: 0,
    error: null,
  };
}

/** Runs a scan through to a delivered id, the way the host would. */
function beginScan(scanId: string) {
  useStore.getState().startScan('C:\\');
  bridge.receive(started(scanId));
}

/** The request id the store generated the last time it asked for this folder. */
function requestIdFor(path: string): string {
  const sent = [...bridge.sent].reverse().find((m) => m.type === 'DrillDown' && m.path === path);
  if (!sent || sent.type !== 'DrillDown') throw new Error(`no DrillDown was sent for ${path}`);
  return sent.requestId;
}

/** Finishes a scan of C:\\ and answers the request for its first level. */
function finishScanOf(scanId: string) {
  beginScan(scanId);
  bridge.receive({ type: 'ScanComplete', scanId, elapsedMs: 10, coverage });
  bridge.receive(listing(scanId, requestIdFor('C:\\'), 'C:\\'));
}

const treeOf = (path: string) => useStore.getState().tree[pathKey(path)];

beforeEach(() => {
  useStore.setState(initialState, true);
  bridge.reset();
});

describe('scan lifecycle', () => {
  it('adopts the scan id the host assigns', () => {
    beginScan('scan-a');

    expect(useStore.getState().scanId).toBe('scan-a');
    expect(useStore.getState().isScanning).toBe(true);
    expect(useStore.getState().scanEngine).toBe('Fast scan');
  });

  it('asks for a path and leaves the engine to the host', () => {
    // The UI used to send mode: 'fast' | 'standard' from a checkbox. Which engine
    // suits a path depends on whether it is a whole NTFS volume, which the host
    // knows and the front end does not.
    useStore.getState().startScan('D:\\');

    expect(bridge.sent.at(-1)).toEqual({ type: 'StartScan', path: 'D:\\', excludes: [] });
  });

  it('names no engine at all', () => {
    useStore.getState().startScan('D:\\');

    expect(bridge.sent.at(-1)).not.toHaveProperty('mode');
  });

  it('cancels with the id of the scan on screen', () => {
    beginScan('scan-a');
    useStore.getState().cancelScan();

    expect(bridge.sent.at(-1)).toEqual({ type: 'CancelScan', scanId: 'scan-a' });
    expect(useStore.getState().isScanning).toBe(false);
  });
});

describe('messages are scoped to the active scan', () => {
  it('applies batches belonging to the current scan', () => {
    beginScan('scan-a');
    bridge.receive(batch('scan-a', 500));

    expect(useStore.getState().topFolders[0].bytes).toBe(500);
  });

  it('discards a late batch from a scan the user has left', () => {
    beginScan('scan-a');
    bridge.receive(batch('scan-a', 500));

    // The user starts a new scan; the previous one's last batch arrives afterwards.
    beginScan('scan-b');
    bridge.receive(batch('scan-a', 999_999));

    expect(useStore.getState().topFolders).toEqual([]);
  });

  it('discards late progress from a cancelled scan', () => {
    beginScan('scan-a');
    beginScan('scan-b');
    bridge.receive(progress('scan-a', 1_000_000));

    expect(useStore.getState().progress.filesScanned).toBe(0);
  });

  it('discards a completion for the wrong scan', () => {
    beginScan('scan-a');
    beginScan('scan-b');
    bridge.receive({ type: 'ScanComplete', scanId: 'scan-a', elapsedMs: 10, coverage });

    expect(useStore.getState().hasResults).toBe(false);
    expect(useStore.getState().isScanning).toBe(true);
  });

  it('accepts the completion for the scan on screen', () => {
    beginScan('scan-b');
    bridge.receive({ type: 'ScanComplete', scanId: 'scan-b', elapsedMs: 4321, coverage });

    expect(useStore.getState().hasResults).toBe(true);
    expect(useStore.getState().isScanning).toBe(false);
    expect(useStore.getState().elapsedMs).toBe(4321);
  });

  it('stops scanning on a terminal failure that is not tied to any scan', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'ScanError', message: 'Path not found', scanId: null, terminal: true });

    expect(useStore.getState().error).toBe('Path not found');
    expect(useStore.getState().isScanning).toBe(false);
  });

  it('stops scanning on a terminal failure of the scan itself', () => {
    beginScan('scan-a');
    bridge.receive({
      type: 'ScanError',
      message: 'Scan error: the volume was disconnected',
      scanId: 'scan-a',
      terminal: true,
    });

    // The defect this guards: a scoped error was treated as a notice, so a scan
    // that had actually died still showed a running spinner and a Stop button.
    expect(useStore.getState().error).toContain('disconnected');
    expect(useStore.getState().isScanning).toBe(false);
  });

  it('treats a non-terminal notice as informational, not the end of the scan', () => {
    beginScan('scan-a');
    bridge.receive({
      type: 'ScanError',
      message: 'Administrator rights were declined, so Topiary used the standard scan instead.',
      scanId: 'scan-a',
      terminal: false,
    });

    expect(useStore.getState().error).toContain('standard scan');
    expect(useStore.getState().isScanning).toBe(true);
  });

  it('a failure unrelated to scanning does not stop the scan', () => {
    beginScan('scan-a');
    bridge.receive({
      type: 'ScanError',
      message: 'Failed to save API key: access denied',
      scanId: null,
      terminal: false,
    });

    expect(useStore.getState().isScanning).toBe(true);
  });

  it('drops a directory listing for a stale scan', () => {
    beginScan('scan-a');
    beginScan('scan-b');
    bridge.receive(listing('scan-a', 'req-1', 'C:\\Windows'));

    expect(useStore.getState().tree).toEqual({});
  });
});

describe('the treemap', () => {
  const requests = () => bridge.sent.filter((m) => m.type === 'GetTreemap');
  const nodes = [{ parent: -1, kind: 'folder' as const, name: 'C:\\', bytes: 1, allocatedBytes: 1, fileCount: 1 }];

  it('is asked for once, when the scan finishes, and cleared by the next one', () => {
    finishScanOf('scan-a');
    const [request] = requests();
    expect(requests()).toHaveLength(1);
    expect(request).toMatchObject({ scanId: 'scan-a' });

    bridge.receive({ type: 'Treemap', scanId: 'scan-a', requestId: request.requestId, nodes });
    expect(useStore.getState().treemap).toEqual(nodes);

    beginScan('scan-b');
    expect(useStore.getState().treemap).toBeNull();
  });

  it('ignores an answer it is not waiting for', () => {
    finishScanOf('scan-a');
    bridge.receive({ type: 'Treemap', scanId: 'scan-a', requestId: 'someone-else', nodes });

    expect(useStore.getState().treemap).toBeNull();
  });

  it('costs nothing while hidden, and is fetched when shown', () => {
    useStore.getState().showTreemap(false);
    finishScanOf('scan-a');
    expect(requests()).toHaveLength(0);

    useStore.getState().showTreemap(true);
    expect(requests()).toHaveLength(1);
  });
});

describe('the folder tree', () => {
  it('opens the scanned folder as soon as the scan finishes', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'ScanComplete', scanId: 'scan-a', elapsedMs: 10, coverage });

    expect(bridge.sent).toContainEqual(expect.objectContaining({ type: 'DrillDown', path: 'C:\\', scanId: 'scan-a' }));
    expect(treeOf('C:\\').loading).toBe(true);
    expect(useStore.getState().selection.folders).toBe('C:\\');
  });

  it('stays shut while the scan is running, when the host has no sizes to give', () => {
    beginScan('scan-a');
    useStore.getState().toggleFolder('C:\\Windows');

    expect(bridge.sent.some((m) => m.type === 'DrillDown')).toBe(false);
  });

  it('keeps what the host returns for a folder', () => {
    finishScanOf('scan-a');
    useStore.getState().toggleFolder('C:\\Windows');
    bridge.receive({
      type: 'DirectoryListing',
      scanId: 'scan-a',
      requestId: requestIdFor('C:\\Windows'),
      path: 'C:\\Windows',
      parentPath: 'C:\\',
      folders: [{ path: 'C:\\Windows\\WinSxS', bytes: 900, allocatedBytes: 910, fileCount: 5, measured: true }],
      files: [{ path: 'C:\\Windows\\notepad.exe', bytes: 10, allocatedBytes: 12 }],
      directFileBytes: 10,
      truncatedEntries: 3,
      error: null,
    });

    expect(treeOf('C:\\Windows')).toMatchObject({ loading: false, truncatedEntries: 3 });
    expect(treeOf('C:\\Windows').folders).toHaveLength(1);
    expect(treeOf('C:\\Windows').files).toHaveLength(1);
  });

  it('accepts answers for several folders in any order', () => {
    finishScanOf('scan-a');
    useStore.getState().toggleFolder('C:\\Windows');
    useStore.getState().toggleFolder('C:\\Users');
    bridge.receive(listing('scan-a', requestIdFor('C:\\Users'), 'C:\\Users'));
    bridge.receive(listing('scan-a', requestIdFor('C:\\Windows'), 'C:\\Windows'));

    expect(treeOf('C:\\Users').loading).toBe(false);
    expect(treeOf('C:\\Windows').loading).toBe(false);
  });

  it('ignores an older answer for a folder that has been asked for again', () => {
    finishScanOf('scan-a');
    useStore.getState().loadFolder('C:\\Users');
    const first = requestIdFor('C:\\Users');
    useStore.getState().loadFolder('C:\\Users');
    bridge.receive(listing('scan-a', first, 'C:\\Users'));

    expect(treeOf('C:\\Users').loading).toBe(true);
  });

  it('reads a folder once, however often it is opened and closed', () => {
    finishScanOf('scan-a');
    for (let i = 0; i < 3; i++) useStore.getState().toggleFolder('C:\\Windows');

    expect(bridge.sent.filter((m) => m.type === 'DrillDown' && m.path === 'C:\\Windows')).toHaveLength(1);
  });

  it('moves the selection to a folder closed over it', () => {
    finishScanOf('scan-a');
    useStore.getState().toggleFolder('C:\\Windows');
    useStore.getState().select('folders', 'C:\\Windows\\WinSxS');
    useStore.getState().toggleFolder('C:\\Windows');

    expect(useStore.getState().selection.folders).toBe('C:\\Windows');
  });

  it('opens every folder above a file to show it', () => {
    finishScanOf('scan-a');
    useStore.getState().setView('files');
    useStore.getState().revealInTree('C:\\Users\\you\\big.iso');

    const state = useStore.getState();
    expect(state.view).toBe('folders');
    expect(state.selection.folders).toBe('C:\\Users\\you\\big.iso');
    expect(state.expanded).toMatchObject({ 'c:': true, 'c:\\users': true, 'c:\\users\\you': true });
    expect(state.expanded['c:\\users\\you\\big.iso']).toBeUndefined();
  });

  it('will not reveal something outside the scan', () => {
    finishScanOf('scan-a');
    useStore.getState().revealInTree('D:\\elsewhere');

    expect(useStore.getState().selection.folders).toBe('C:\\');
  });

  it('is cleared by a new scan, along with answers still on their way', () => {
    finishScanOf('scan-a');
    useStore.getState().toggleFolder('C:\\Windows');
    const requestId = requestIdFor('C:\\Windows');
    useStore.getState().startScan('D:\\');
    bridge.receive(started('scan-a')); // even if the scan id were to match
    bridge.receive(listing('scan-a', requestId, 'C:\\Windows'));

    expect(useStore.getState().tree).toEqual({});
  });
});

describe('AI privacy', () => {
  it('sends nothing until consent is given', () => {
    beginScan('scan-a');
    useStore.getState().generateAIInsights();

    expect(bridge.sent.some((m) => m.type === 'GenerateAIInsights')).toBe(false);
    expect(useStore.getState().aiStatus).toBe('consent-required');
  });

  it('generates once consent has been recorded by the host', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    useStore.getState().generateAIInsights();

    expect(bridge.sent.at(-1)).toMatchObject({ type: 'GenerateAIInsights', scanId: 'scan-a' });
    expect(useStore.getState().aiStatus).toBe('loading');
  });

  it('continues automatically when consent arrives while the gate is showing', () => {
    beginScan('scan-a');
    useStore.getState().generateAIInsights(); // blocked: no consent
    bridge.receive({ type: 'AIConsentStatus', enabled: true });

    expect(bridge.sent.some((m) => m.type === 'GenerateAIInsights')).toBe(true);
    expect(useStore.getState().aiStatus).toBe('loading');
  });

  it('never generates on its own after a scan completes', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    bridge.receive({ type: 'ScanComplete', scanId: 'scan-a', elapsedMs: 10, coverage });

    // Completing a scan must not be a trigger to transmit anything.
    expect(bridge.sent.some((m) => m.type === 'GenerateAIInsights')).toBe(false);
    expect(useStore.getState().aiStatus).toBe('idle');
  });

  it('asks the host for the exact payload before sending', () => {
    beginScan('scan-a');
    useStore.getState().requestAIPreview();
    bridge.receive({
      type: 'AIPreview',
      scanId: 'scan-a',
      endpoint: 'https://api.openai.com/v1/responses',
      model: 'gpt-5.6-luna',
      payload: 'Scan root: C:\\',
    });

    expect(bridge.sent.at(-1)).toEqual({ type: 'GetAIPreview', scanId: 'scan-a' });
    expect(useStore.getState().aiPreview?.payload).toBe('Scan root: C:\\');
  });

  it('forgets consent when the host says it was withdrawn', () => {
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    bridge.receive({ type: 'AIConsentStatus', enabled: false });

    expect(useStore.getState().aiConsent).toBe(false);
  });

  it('withdrawing consent mid-request leaves the panel usable, not spinning', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    useStore.getState().generateAIInsights();
    expect(useStore.getState().aiStatus).toBe('loading');

    // The user turns the feature off while the request is in flight. The host
    // cancels it and answers, but the panel must not depend on that arriving.
    bridge.receive({ type: 'AIConsentStatus', enabled: false });

    expect(useStore.getState().aiConsent).toBe(false);
    expect(useStore.getState().aiStatus).toBe('consent-required');
  });

  it('a cancelled request answered by the host still resolves the panel', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    useStore.getState().generateAIInsights();
    const request = bridge.sent.at(-1) as { requestId: string };

    bridge.receive({
      type: 'AIInsights',
      status: 'consent-required',
      insights: [],
      error: null,
      scanId: 'scan-a',
      requestId: request.requestId,
    });

    expect(useStore.getState().aiStatus).toBe('consent-required');
  });

  it('a timeout reported by the host surfaces as a retryable error', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    useStore.getState().generateAIInsights();
    const request = bridge.sent.at(-1) as { requestId: string };

    bridge.receive({
      type: 'AIInsights',
      status: 'error',
      insights: [],
      error: 'OpenAI did not respond within 90 seconds.',
      scanId: 'scan-a',
      requestId: request.requestId,
    });

    expect(useStore.getState().aiStatus).toBe('error');
    expect(useStore.getState().aiError).toContain('90 seconds');
  });
});

describe('AI answers are scoped to the request that asked', () => {
  it('accepts the answer to the request in flight', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    useStore.getState().generateAIInsights();

    const request = bridge.sent.at(-1) as { requestId: string };
    bridge.receive({
      type: 'AIInsights',
      status: 'ok',
      insights: [
        {
          title: 'Fresh',
          description: '',
          category: 'cache',
          potentialSavingsGB: 1,
          priority: 'high',
          action: '',
          path: null,
        },
      ],
      error: null,
      scanId: 'scan-a',
      requestId: request.requestId,
    });

    expect(useStore.getState().aiStatus).toBe('done');
    expect(useStore.getState().aiInsights[0].title).toBe('Fresh');
  });

  it('discards an answer to a request the user superseded', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    useStore.getState().generateAIInsights();
    const first = bridge.sent.at(-1) as { requestId: string };

    useStore.getState().generateAIInsights(); // the user asked again

    bridge.receive({
      type: 'AIInsights',
      status: 'ok',
      insights: [
        {
          title: 'Stale',
          description: '',
          category: 'cache',
          potentialSavingsGB: 1,
          priority: 'high',
          action: '',
          path: null,
        },
      ],
      error: null,
      scanId: 'scan-a',
      requestId: first.requestId,
    });

    expect(useStore.getState().aiInsights).toEqual([]);
    expect(useStore.getState().aiStatus).toBe('loading');
  });

  it('discards an answer that belongs to a previous scan', () => {
    beginScan('scan-a');
    bridge.receive({ type: 'AIConsentStatus', enabled: true });
    useStore.getState().generateAIInsights();
    const request = bridge.sent.at(-1) as { requestId: string };

    beginScan('scan-b');

    bridge.receive({
      type: 'AIInsights',
      status: 'ok',
      insights: [
        {
          title: 'From the last drive',
          description: '',
          category: 'cache',
          potentialSavingsGB: 1,
          priority: 'high',
          action: '',
          path: null,
        },
      ],
      error: null,
      scanId: 'scan-a',
      requestId: request.requestId,
    });

    expect(useStore.getState().aiInsights).toEqual([]);
  });
});

describe('app info', () => {
  it('records what the host reports about itself', () => {
    bridge.receive({
      type: 'AppInfo',
      version: '1.0.0',
      isElevated: true,
      webView2Version: '126',
    });

    expect(useStore.getState().appInfo).toEqual({
      version: '1.0.0',
      isElevated: true,
      webView2Version: '126',
    });
  });
});

describe('size basis', () => {
  it('defaults to the space actually occupied', () => {
    expect(useStore.getState().sizeBasis).toBe('allocated');
  });

  it('survives a new scan', () => {
    useStore.getState().setSizeBasis('logical');
    beginScan('scan-a');

    expect(useStore.getState().sizeBasis).toBe('logical');
  });
});

describe('moving something to the Recycle Bin', () => {
  const file = 'C:\\Users\\you\\Videos\\trip.mp4';

  function finishScan(paths: string[]) {
    beginScan('scan-a');
    const item = (path: string) => ({ path, bytes: 5, allocatedBytes: 5 });
    bridge.receive({
      ...batch('scan-a', 5),
      topFolders: paths.map((path) => ({ ...item(path), fileCount: 1, measured: true })),
      largestFiles: paths.map(item),
    } as ToWebMessage);
    bridge.receive({ type: 'ScanComplete', scanId: 'scan-a', elapsedMs: 10, coverage });
  }

  function prepared(refusal: string | null = null): ToWebMessage {
    return {
      type: 'RecyclePrepared',
      requestId: useStore.getState().recycle!.requestId,
      path: useStore.getState().recycle!.path,
      isDirectory: false,
      bytes: 5,
      allocatedBytes: 5,
      fileCount: 1,
      warning: null,
      refusal,
    };
  }

  function recycle(path: string, error: string | null = null) {
    useStore.getState().requestRecycle(path);
    bridge.receive(prepared());
    const { requestId } = useStore.getState().recycle!;
    useStore.getState().confirmRecycle();
    bridge.receive({ type: 'RecycleFinished', requestId, path, error });
  }

  const sentTypes = () => bridge.sent.map((m) => m.type);

  it('is not offered while a scan is running', () => {
    beginScan('scan-a');
    useStore.getState().requestRecycle(file);

    expect(useStore.getState().recycle).toBeNull();
    expect(sentTypes()).not.toContain('PrepareRecycle');
  });

  it('confirms nothing until the host has described the item', () => {
    finishScan([file]);
    useStore.getState().requestRecycle(file);
    useStore.getState().confirmRecycle();
    expect(sentTypes()).not.toContain('ConfirmRecycle');

    bridge.receive(prepared());
    useStore.getState().confirmRecycle();
    useStore.getState().confirmRecycle(); // a double click is one deletion
    expect(sentTypes().filter((t) => t === 'ConfirmRecycle')).toHaveLength(1);
  });

  it('has nothing to confirm after a refusal', () => {
    finishScan([file]);
    useStore.getState().requestRecycle(file);
    bridge.receive(prepared('Windows needs this.'));
    useStore.getState().confirmRecycle();

    expect(useStore.getState().recycle).toMatchObject({ phase: 'refused', message: 'Windows needs this.' });
    expect(sentTypes()).not.toContain('ConfirmRecycle');
  });

  it('ignores an answer that arrives after the dialog was closed', () => {
    finishScan([file]);
    useStore.getState().requestRecycle(file);
    const late = prepared();
    useStore.getState().dismissRecycle();
    bridge.receive(late);

    expect(useStore.getState().recycle).toBeNull();
    expect(sentTypes()).toContain('CancelRecycle');
  });

  it('cannot be dismissed once it is happening', () => {
    finishScan([file]);
    useStore.getState().requestRecycle(file);
    bridge.receive(prepared());
    useStore.getState().confirmRecycle();
    useStore.getState().dismissRecycle();

    expect(useStore.getState().recycle?.phase).toBe('moving');
  });

  it('removes a recycled folder and its contents from the lists, and nothing else', () => {
    finishScan(['C:\\Games', 'C:\\Games\\save.dat', 'C:\\Games2']);
    recycle('C:\\Games');

    const state = useStore.getState();
    expect(state.recycle).toBeNull();
    expect(state.recycled).toEqual(['C:\\Games']);
    expect(state.topFolders.map((f) => f.path)).toEqual(['C:\\Games2']);
    expect(state.largestFiles.map((f) => f.path)).toEqual(['C:\\Games2']);
  });

  it('keeps everything listed when the move fails', () => {
    finishScan([file]);
    recycle(file, 'An app is using this.');

    const state = useStore.getState();
    expect(state.recycle).toMatchObject({ phase: 'failed', message: 'An app is using this.' });
    expect(state.recycled).toEqual([]);
    expect(state.largestFiles).toHaveLength(1);
  });

  it('takes it out of the tree at once and reads its folder again', () => {
    const folder = 'C:\\Users\\you\\Videos';
    finishScan([file]);
    useStore.getState().toggleFolder(folder);
    bridge.receive({
      ...listing('scan-a', requestIdFor(folder), folder),
      files: [{ path: file, bytes: 5, allocatedBytes: 5 }],
    } as ToWebMessage);
    useStore.getState().select('folders', file);
    bridge.sent.length = 0;
    recycle(file);

    expect(treeOf(folder).files).toEqual([]);
    expect(useStore.getState().selection.folders).toBe(folder);
    expect(bridge.sent.at(-1)).toMatchObject({ type: 'DrillDown', path: folder });
  });

  it('forgets everything it knew inside a folder that has gone', () => {
    finishScan(['C:\\Games']);
    useStore.getState().toggleFolder('C:\\Games');
    useStore.getState().toggleFolder('C:\\Games\\Saves');
    recycle('C:\\Games');

    expect(Object.keys(useStore.getState().tree)).toEqual(['c:']);
    expect(Object.keys(useStore.getState().expanded)).toEqual(['c:']);
  });

  it('does not read a folder the tree never opened', () => {
    finishScan([file]);
    bridge.sent.length = 0;
    recycle(file);

    expect(sentTypes()).not.toContain('DrillDown');
  });

  it('asks for the drive root, not the current directory on it', () => {
    finishScan(['C:\\Games']);
    recycle('C:\\Games');

    expect(bridge.sent.at(-1)).toMatchObject({ type: 'DrillDown', path: 'C:\\' });
  });

  it('forgets what was recycled once a new scan starts', () => {
    finishScan([file]);
    recycle(file);
    useStore.getState().startScan('C:\\');

    expect(useStore.getState().recycled).toEqual([]);
  });
});
