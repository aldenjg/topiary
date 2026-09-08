import { useEffect, useState } from 'react';
import {
  CircleCheck,
  Eye,
  FolderOpen,
  KeyRound,
  Loader2,
  Lock,
  RefreshCw,
  ShieldCheck,
  Sparkles,
  TriangleAlert,
} from 'lucide-react';
import { useStore } from '../store';
import { formatBytes } from '../utils';

const PRIORITY: Record<string, { label: string; color: string }> = {
  high: { label: 'High', color: 'var(--color-critical)' },
  medium: { label: 'Medium', color: '#fab219' },
  low: { label: 'Low', color: 'var(--color-ink-muted)' },
};

const CATEGORY_LABEL: Record<string, string> = {
  cache: 'Cache',
  media: 'Media',
  development: 'Development',
  system: 'System',
  documents: 'Documents',
  apps: 'Apps',
  other: 'General',
};

/**
 * Cleanup suggestions from OpenAI.
 *
 * Nothing is sent automatically. Generation is a button, the first use requires
 * reading and accepting a preview of the exact text that will be transmitted,
 * and consent can be withdrawn from Settings at any time.
 */
export function AIInsights() {
  const {
    aiInsights,
    aiStatus,
    aiError,
    aiConsent,
    hasApiKey,
    progress,
    isScanning,
    hasResults,
    generateAIInsights,
    openPath,
  } = useStore();

  const ready = hasResults && progress.filesScanned > 0 && !isScanning;
  if (!ready) return null;

  const canRegenerate = aiStatus === 'done' || aiStatus === 'error';

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface p-5">
      <div className="flex items-start justify-between gap-3">
        <div>
          <h2 className="flex items-center gap-2 text-sm font-semibold">
            <Sparkles className="h-4 w-4 text-accent" />
            Cleanup suggestions
          </h2>
          <p className="mt-0.5 text-xs text-ink-muted">
            Optional. Sends a summary of this scan — including folder paths — to OpenAI when you ask it to.
          </p>
        </div>
        {canRegenerate && (
          <button
            onClick={generateAIInsights}
            className="flex shrink-0 items-center gap-1.5 rounded-lg border border-hairline px-3 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised"
          >
            <RefreshCw className="h-3 w-3" />
            {aiStatus === 'error' ? 'Retry' : 'Regenerate'}
          </button>
        )}
      </div>

      {aiStatus === 'loading' ? (
        <div className="flex items-center justify-center gap-2.5 py-8 text-sm text-ink-muted">
          <Loader2 className="h-4 w-4 animate-spin" />
          Asking OpenAI about this scan…
        </div>
      ) : aiStatus === 'unavailable' || hasApiKey === false ? (
        <ApiKeyForm />
      ) : aiStatus === 'consent-required' || !aiConsent ? (
        <ConsentGate />
      ) : aiStatus === 'idle' ? (
        <IdlePrompt onGenerate={generateAIInsights} />
      ) : aiStatus === 'error' ? (
        <div className="flex items-center justify-center gap-2.5 py-6 text-sm text-ink-muted">
          <TriangleAlert className="h-4 w-4 shrink-0" style={{ color: 'var(--color-critical)' }} />
          <span>Suggestion generation failed{aiError ? `: ${aiError}` : '.'}</span>
        </div>
      ) : aiInsights.length === 0 ? (
        <div className="flex items-center justify-center gap-2.5 py-6 text-sm text-ink-muted">
          <CircleCheck className="h-4 w-4 shrink-0 text-good" />
          Nothing stands out — this scan looks tidy.
        </div>
      ) : (
        <div className="mt-4 space-y-2.5">
          {aiInsights.map((insight, index) => {
            const priority = PRIORITY[insight.priority] ?? PRIORITY.medium;
            return (
              <div key={index} className="rounded-lg border border-hairline bg-raised/50 p-4">
                <div className="flex items-start justify-between gap-3">
                  <div className="text-sm font-medium">{insight.title}</div>
                  <div className="flex shrink-0 items-center gap-3 text-xs text-ink-muted">
                    <span>{CATEGORY_LABEL[insight.category] ?? insight.category}</span>
                    <span className="flex items-center gap-1.5">
                      <span className="h-1.5 w-1.5 rounded-full" style={{ backgroundColor: priority.color }} />
                      {priority.label}
                    </span>
                  </div>
                </div>
                <p className="mt-1 text-sm text-ink-secondary">{insight.description}</p>
                {insight.action && (
                  <p className="mt-2 text-sm text-ink-secondary">
                    <span className="font-medium text-ink">Next step:</span> {insight.action}
                  </p>
                )}
                <div className="mt-2 flex items-center gap-4">
                  {insight.potentialSavingsGB > 0 && (
                    <span className="text-xs font-medium text-good">
                      Could free up ~{formatBytes(insight.potentialSavingsGB * 1024 ** 3)}
                    </span>
                  )}
                  {insight.path && (
                    <button
                      onClick={() => openPath(insight.path!)}
                      className="flex items-center gap-1 text-xs text-ink-muted transition-colors hover:text-ink"
                      title={insight.path}
                    >
                      <FolderOpen className="h-3 w-3" />
                      Open folder
                    </button>
                  )}
                </div>
              </div>
            );
          })}
        </div>
      )}
    </section>
  );
}

function IdlePrompt({ onGenerate }: { onGenerate: () => void }) {
  return (
    <div className="flex flex-col items-center gap-3 py-7 text-center">
      <p className="max-w-md text-sm text-ink-muted">
        Topiary can ask OpenAI to look at this scan's folder and file-type totals and suggest what to clean up.
      </p>
      <button
        onClick={onGenerate}
        className="flex items-center gap-2 rounded-lg bg-accent px-4 py-2 text-sm font-medium text-white transition-opacity hover:opacity-90"
      >
        <Sparkles className="h-3.5 w-3.5" />
        Generate suggestions
      </button>
    </div>
  );
}

/**
 * First use: show exactly what would be transmitted before asking for agreement.
 * The preview is generated by the same code that builds the request, so it cannot
 * describe something other than what is sent.
 */
function ConsentGate() {
  const { aiPreview, requestAIPreview, setAIConsent } = useStore();
  const [showPreview, setShowPreview] = useState(false);

  useEffect(() => {
    if (showPreview && !aiPreview) requestAIPreview();
  }, [showPreview, aiPreview, requestAIPreview]);

  return (
    <div className="mt-4 rounded-lg border border-hairline bg-raised/40 p-4">
      <div className="flex items-start gap-2.5">
        <ShieldCheck className="mt-0.5 h-4 w-4 shrink-0 text-accent" />
        <div className="min-w-0 flex-1">
          <div className="text-sm font-medium">Before anything is sent</div>
          <ul className="mt-2 space-y-1 text-xs text-ink-muted">
            <li>
              • A text summary of this scan goes to OpenAI: the scan root, your largest folders{' '}
              <span className="text-ink-secondary">with their real paths</span>, file-extension totals, and drive
              capacity.
            </li>
            <li>• Individual file names and file contents are never included.</li>
            <li>
              • Requests are sent with <code className="rounded bg-raised px-1">store: false</code>, so OpenAI does not
              retain them as application state.
            </li>
            <li>• Your API key stays on this PC, encrypted with Windows DPAPI.</li>
            <li>• You can turn this off again at any time in Settings.</li>
          </ul>

          <div className="mt-3 flex flex-wrap items-center gap-2">
            <button
              onClick={() => setShowPreview((value) => !value)}
              className="flex items-center gap-1.5 rounded-lg border border-hairline px-3 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised"
            >
              <Eye className="h-3 w-3" />
              {showPreview ? 'Hide' : 'Show me exactly what will be sent'}
            </button>
            <button
              onClick={() => setAIConsent(true)}
              className="rounded-lg bg-accent px-3.5 py-1.5 text-xs font-medium text-white transition-opacity hover:opacity-90"
            >
              Send this to OpenAI
            </button>
          </div>

          {showPreview && (
            <div className="mt-3">
              {aiPreview ? (
                <>
                  <div className="text-xs text-ink-muted">
                    POST {aiPreview.endpoint} · model {aiPreview.model}
                  </div>
                  <pre className="mt-1.5 max-h-72 overflow-auto rounded-lg border border-hairline bg-plane p-3 font-mono text-[11px] leading-relaxed text-ink-secondary">
                    {aiPreview.payload}
                  </pre>
                </>
              ) : (
                <div className="flex items-center gap-2 py-3 text-xs text-ink-muted">
                  <Loader2 className="h-3 w-3 animate-spin" />
                  Building the preview…
                </div>
              )}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

/**
 * Shown when no API key is configured: lets the user paste their own OpenAI
 * key. The host encrypts it with Windows DPAPI (current-user scope) before
 * storing — it never exists on disk in plaintext.
 */
function ApiKeyForm() {
  const setApiKey = useStore((s) => s.setApiKey);
  const [key, setKey] = useState('');
  const [saving, setSaving] = useState(false);

  return (
    <div className="mx-auto max-w-md py-5">
      <div className="flex items-center justify-center gap-2 text-sm text-ink-secondary">
        <KeyRound className="h-4 w-4 shrink-0 text-accent" />
        Add your OpenAI API key to enable cleanup suggestions
      </div>
      <form
        className="mt-3 flex gap-2"
        onSubmit={(e) => {
          e.preventDefault();
          if (!key.trim() || saving) return;
          setApiKey(key.trim());
          setSaving(true); // host confirms via ApiKeyStatus
        }}
      >
        <input
          type="password"
          value={key}
          onChange={(e) => setKey(e.target.value)}
          placeholder="sk-…"
          autoComplete="off"
          className="min-w-0 flex-1 rounded-lg border border-hairline bg-raised/50 px-3 py-2 font-mono text-xs placeholder:text-ink-muted focus:border-accent/60 focus:outline-none"
        />
        <button
          type="submit"
          disabled={!key.trim() || saving}
          className="rounded-lg bg-accent px-4 py-2 text-xs font-medium text-white transition-opacity hover:opacity-90 disabled:opacity-40"
        >
          {saving ? 'Saving…' : 'Save'}
        </button>
      </form>
      <p className="mt-2.5 flex items-start gap-1.5 text-xs text-ink-muted">
        <Lock className="mt-0.5 h-3 w-3 shrink-0" />
        Stored encrypted on this PC (Windows DPAPI, tied to your Windows account) and only ever sent to OpenAI. Get a key
        at platform.openai.com, or manage it anytime from Settings in the top-right corner. Saving a key does not send
        anything on its own.
      </p>
    </div>
  );
}
