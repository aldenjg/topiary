import { useEffect, useState } from 'react';
import { CircleCheck, CircleDashed, KeyRound, Lock, Trash2, X } from 'lucide-react';
import { useStore } from '../store';
import { hasBridge } from '../utils';

/**
 * App settings, reachable from the header at any time. Currently holds the
 * OpenAI API key used for cleanup suggestions: the host encrypts it with
 * Windows DPAPI (current-user scope) before it touches disk, and the UI only
 * ever learns whether a key exists — never the key itself.
 */
export function SettingsDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { hasApiKey, apiKeySource, setApiKey, clearApiKey } = useStore();
  const [draft, setDraft] = useState('');
  const [justSaved, setJustSaved] = useState(false);
  const bridged = hasBridge();

  useEffect(() => {
    if (!open) return;
    setDraft('');
    setJustSaved(false);
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, onClose]);

  if (!open) return null;

  const save = () => {
    const key = draft.trim();
    if (!key) return;
    setApiKey(key);
    setDraft('');
    setJustSaved(true);
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center bg-black/60 p-6 pt-24"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label="Settings"
        className="animate-rise w-full max-w-lg rounded-xl border border-hairline bg-surface shadow-2xl"
      >
        <div className="flex items-center justify-between border-b border-hairline px-5 py-4">
          <h2 className="text-sm font-semibold">Settings</h2>
          <button
            onClick={onClose}
            aria-label="Close settings"
            className="rounded-md p-1 text-ink-muted transition-colors hover:bg-raised hover:text-ink"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="px-5 py-4">
          <div className="flex items-start justify-between gap-4">
            <div>
              <h3 className="flex items-center gap-2 text-sm font-medium">
                <KeyRound className="h-4 w-4 text-accent" />
                OpenAI API key
              </h3>
              <p className="mt-1 text-xs text-ink-muted">
                Powers the AI cleanup suggestions after each scan. Only aggregated
                statistics are analyzed — file names and contents never leave this PC.
              </p>
            </div>
            <span
              className="flex shrink-0 items-center gap-1.5 rounded-full border border-hairline px-2.5 py-1 text-xs"
              style={{ color: hasApiKey ? 'var(--color-good)' : 'var(--color-ink-muted)' }}
            >
              {hasApiKey ? <CircleCheck className="h-3 w-3" /> : <CircleDashed className="h-3 w-3" />}
              {hasApiKey ? 'Key configured' : hasApiKey === null ? 'Checking…' : 'No key saved'}
            </span>
          </div>

          {bridged ? (
            <>
              <form
                className="mt-4 flex gap-2"
                onSubmit={(e) => {
                  e.preventDefault();
                  save();
                }}
              >
                <input
                  type="password"
                  value={draft}
                  onChange={(e) => {
                    setDraft(e.target.value);
                    setJustSaved(false);
                  }}
                  placeholder={hasApiKey ? 'Paste a new key to replace the current one' : 'sk-…'}
                  autoComplete="off"
                  autoFocus
                  className="min-w-0 flex-1 rounded-lg border border-hairline bg-raised/50 px-3 py-2 font-mono text-xs placeholder:font-sans placeholder:text-ink-muted focus:border-accent/60 focus:outline-none"
                />
                <button
                  type="submit"
                  disabled={!draft.trim()}
                  className="rounded-lg bg-accent px-4 py-2 text-xs font-medium text-white transition-opacity hover:opacity-90 disabled:opacity-40"
                >
                  {hasApiKey ? 'Replace' : 'Save'}
                </button>
              </form>

              <div className="mt-3 flex items-center justify-between gap-4">
                <p className="flex items-start gap-1.5 text-xs text-ink-muted">
                  <Lock className="mt-0.5 h-3 w-3 shrink-0" />
                  <span>
                    Encrypted with Windows DPAPI, tied to your Windows account on this PC,
                    and only ever sent to OpenAI. Get a key at platform.openai.com.
                  </span>
                </p>
                {apiKeySource === 'stored' && (
                  <button
                    onClick={clearApiKey}
                    className="flex shrink-0 items-center gap-1.5 rounded-lg border border-hairline px-3 py-1.5 text-xs text-ink-secondary transition-colors hover:border-critical/50 hover:text-critical"
                  >
                    <Trash2 className="h-3 w-3" />
                    Remove key
                  </button>
                )}
              </div>

              {justSaved && hasApiKey && (
                <p className="mt-3 flex items-center gap-1.5 text-xs text-good">
                  <CircleCheck className="h-3 w-3" />
                  Key saved securely.
                </p>
              )}

              {apiKeySource === 'environment' && (
                <p className="mt-3 rounded-lg border border-hairline bg-raised/50 px-3 py-2.5 text-xs text-ink-muted">
                  Currently using the <span className="font-mono">OPENAI_API_KEY</span> environment
                  variable. A key saved here takes precedence over it.
                </p>
              )}
            </>
          ) : (
            <p className="mt-4 rounded-lg border border-hairline bg-raised/50 px-3 py-2.5 text-xs text-ink-muted">
              This is the browser preview — API key management is available in the desktop app.
            </p>
          )}
        </div>
      </div>
    </div>
  );
}
