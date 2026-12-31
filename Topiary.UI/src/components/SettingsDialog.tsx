import { useEffect, useState } from 'react';
import { X } from 'lucide-react';
import { useStore } from '../store';
import { hasBridge } from '../utils';

/**
 * App settings, reachable from the toolbar at any time: the OpenAI API key, the
 * consent that governs whether anything is sent at all, and a local diagnostics
 * export for bug reports.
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
      className="fixed inset-0 z-50 flex items-start justify-center overflow-y-auto bg-black/60 p-6 pt-20"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label="Settings"
        className="w-full max-w-lg rounded border border-baseline bg-surface shadow-xl shadow-black/50"
      >
        <div className="flex items-center justify-between border-b border-hairline px-5 py-3">
          <h2 className="text-[15px] font-semibold">Settings</h2>
          <button
            onClick={onClose}
            aria-label="Close settings"
            className="p-1 text-ink-muted hover:text-ink"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="divide-y divide-hairline">
          <AiConsentSection bridged={bridged} />

          <section className="px-5 py-4">
            <div className="flex items-start justify-between gap-4">
              <div>
                <h3 className="font-semibold">OpenAI API key</h3>
                <p className="mt-1 text-xs text-ink-muted">
                  Needed for cleanup suggestions. Storing a key does not send anything by itself.
                </p>
              </div>
              <span className="shrink-0 text-xs text-ink-secondary">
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
                    className="field flex-1 font-mono placeholder:font-sans"
                  />
                  <button
                    type="submit"
                    disabled={!draft.trim()}
                    className="btn btn-primary"
                  >
                    {hasApiKey ? 'Replace' : 'Save'}
                  </button>
                </form>

                <div className="mt-3 flex items-center justify-between gap-4">
                  <p className="text-xs text-ink-muted">
                    Encrypted with Windows DPAPI, tied to your Windows account on this PC, and only ever sent to OpenAI.
                    Get a key at platform.openai.com.
                  </p>
                  {apiKeySource === 'stored' && (
                    <button
                      onClick={clearApiKey}
                      className="btn"
                    >
                      Remove key
                    </button>
                  )}
                </div>

                {justSaved && hasApiKey && (
                  <p className="mt-3 text-xs text-good">Key saved, encrypted.</p>
                )}

                {apiKeySource === 'environment' && (
                  <p className="mt-3 text-xs text-ink-secondary">
                    Currently using the <span className="font-mono">OPENAI_API_KEY</span> environment variable. A key
                    saved here takes precedence over it.
                  </p>
                )}
              </>
            ) : (
              <p className="mt-4 text-xs text-ink-secondary">
                This is the browser preview — API key management is available in the desktop app.
              </p>
            )}
          </section>

          <DiagnosticsSection bridged={bridged} />
          <AboutSection />
        </div>
      </div>
    </div>
  );
}

function AiConsentSection({ bridged }: { bridged: boolean }) {
  const { aiConsent, setAIConsent } = useStore();

  return (
    <section className="px-5 py-4">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h3 className="font-semibold">Send scan summaries to OpenAI</h3>
          <p className="mt-1 text-xs text-ink-muted">
            When on, asking for cleanup suggestions sends this scan's folder paths, folder sizes, file-extension totals
            and drive capacity to OpenAI. File names and file contents are never sent, and requests opt out of
            retention. Nothing is ever sent unless you press "Generate suggestions".
          </p>
        </div>
        <button
          role="switch"
          aria-checked={aiConsent}
          aria-label="Send scan summaries to OpenAI"
          disabled={!bridged}
          onClick={() => setAIConsent(!aiConsent)}
          className={`mt-0.5 h-5 w-9 shrink-0 rounded-full p-0.5 transition-colors disabled:opacity-40 ${
            aiConsent ? 'bg-accent' : 'bg-baseline'
          }`}
        >
          <span
            className={`block h-4 w-4 rounded-full bg-white transition-transform ${
              aiConsent ? 'translate-x-4' : 'translate-x-0'
            }`}
          />
        </button>
      </div>
    </section>
  );
}

function DiagnosticsSection({ bridged }: { bridged: boolean }) {
  const { diagnosticsPath, exportDiagnostics } = useStore();

  return (
    <section className="px-5 py-4">
      <h3 className="font-semibold">Diagnostics</h3>
      <p className="mt-1 text-xs text-ink-muted">
        Writes a plain-text file with app and Windows versions, drive layout, this session's scan totals and recent log
        lines. It stays on this PC — read it before attaching it to a bug report.
      </p>
      <button
        onClick={exportDiagnostics}
        disabled={!bridged}
        className="btn mt-3"
      >
        Export support information
      </button>
      {diagnosticsPath && (
        <p className="selectable mt-2 break-all text-xs text-good">Saved to {diagnosticsPath}</p>
      )}
    </section>
  );
}

function AboutSection() {
  const appInfo = useStore((s) => s.appInfo);
  if (!appInfo) return null;

  return (
    <section className="px-5 py-4 text-xs text-ink-muted">
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1">
        <dt>Topiary</dt>
        <dd className="tabular-nums">{appInfo.version}</dd>
        <dt>WebView2</dt>
        <dd className="tabular-nums">{appInfo.webView2Version}</dd>
        <dt>This process</dt>
        <dd>{appInfo.isElevated ? 'running as administrator' : 'running without elevation'}</dd>
      </dl>
    </section>
  );
}
