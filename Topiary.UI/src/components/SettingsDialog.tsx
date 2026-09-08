import { useEffect, useState } from 'react';
import {
  CircleCheck,
  CircleDashed,
  FileText,
  KeyRound,
  LifeBuoy,
  Lock,
  ShieldCheck,
  Trash2,
  X,
} from 'lucide-react';
import { useStore } from '../store';
import { hasBridge } from '../utils';

/**
 * App settings, reachable from the header at any time: the OpenAI API key, the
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

        <div className="divide-y divide-hairline">
          <AiConsentSection bridged={bridged} />

          <section className="px-5 py-4">
            <div className="flex items-start justify-between gap-4">
              <div>
                <h3 className="flex items-center gap-2 text-sm font-medium">
                  <KeyRound className="h-4 w-4 text-accent" />
                  OpenAI API key
                </h3>
                <p className="mt-1 text-xs text-ink-muted">
                  Needed for cleanup suggestions. Storing a key does not send anything by itself.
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
                      Encrypted with Windows DPAPI, tied to your Windows account on this PC, and only ever sent to
                      OpenAI. Get a key at platform.openai.com.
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
                    Currently using the <span className="font-mono">OPENAI_API_KEY</span> environment variable. A key
                    saved here takes precedence over it.
                  </p>
                )}
              </>
            ) : (
              <p className="mt-4 rounded-lg border border-hairline bg-raised/50 px-3 py-2.5 text-xs text-ink-muted">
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
          <h3 className="flex items-center gap-2 text-sm font-medium">
            <ShieldCheck className="h-4 w-4 text-accent" />
            Send scan summaries to OpenAI
          </h3>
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
      <h3 className="flex items-center gap-2 text-sm font-medium">
        <LifeBuoy className="h-4 w-4 text-accent" />
        Diagnostics
      </h3>
      <p className="mt-1 text-xs text-ink-muted">
        Writes a plain-text file with app and Windows versions, drive layout, this session's scan totals and recent log
        lines. It stays on this PC — read it before attaching it to a bug report.
      </p>
      <button
        onClick={exportDiagnostics}
        disabled={!bridged}
        className="mt-3 flex items-center gap-1.5 rounded-lg border border-hairline px-3 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised disabled:opacity-40"
      >
        <FileText className="h-3 w-3" />
        Export support information
      </button>
      {diagnosticsPath && (
        <p className="mt-2 break-all text-xs text-good">Saved to {diagnosticsPath}</p>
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
