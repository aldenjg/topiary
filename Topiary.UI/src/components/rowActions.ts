import type { KeyboardEvent } from 'react';
import { useStore } from '../store';
import { copyText } from '../utils';
import type { MenuItem } from './ContextMenu';

/** What can be done with a file or folder, wherever it is listed. */
export function menuFor(path: string, kind: 'folder' | 'file'): (MenuItem | null)[] {
  const { view, hasResults, openPath, revealInTree, requestRecycle } = useStore.getState();
  return [
    ...(view === 'files' ? [{ label: 'Show in folder tree', disabled: !hasResults, onClick: () => revealInTree(path) }] : []),
    { label: kind === 'folder' ? 'Open in Explorer' : 'Show in Explorer', shortcut: 'Ctrl+E', onClick: () => openPath(path) },
    { label: 'Copy path', shortcut: 'Ctrl+C', onClick: () => void copyText(path) },
    null,
    // Not while a scan runs: the list is still moving under the pointer.
    { label: 'Move to Recycle Bin…', shortcut: 'Del', disabled: !hasResults, onClick: () => requestRecycle(path) },
  ];
}

/** The same actions by keyboard. Returns whether the key was one of them. */
export function handleActionKey(event: KeyboardEvent, path: string): boolean {
  const { openPath, requestRecycle } = useStore.getState();
  const key = event.key.toLowerCase();
  if (key === 'delete') requestRecycle(path);
  else if (event.ctrlKey && key === 'e') openPath(path);
  else if (event.ctrlKey && key === 'c') void copyText(path);
  else return false;
  return true;
}
