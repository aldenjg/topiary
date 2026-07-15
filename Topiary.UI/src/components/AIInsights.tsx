import { useEffect, useState } from 'react';
import { Sparkles, Loader2, FolderOpen, RefreshCw, KeyRound, CircleCheck, TriangleAlert, Lock } from 'lucide-react';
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

export function AIInsights() {
  const { aiInsights, aiStatus, aiError, progress, isScanning, hasResults, generateAIInsights, openPath } = useStore();

  const ready = hasResults && progress.filesScanned > 0 && !isScanning;

  // Auto-generate exactly once per scan: aiStatus starts at 'idle' when a scan
  // begins and only ever moves forward (loading -> done/unavailable/error), so
  // this effect cannot re-fire after a result arrives.
  useEffect(() => {
    if (ready && aiStatus === 'idle') {
      const timer = setTimeout(generateAIInsights, 500);
      return () => clearTimeout(timer);
    }
  }, [ready, aiStatus, generateAIInsights]);

  if (!ready) return null;

  return (
    <section className="animate-rise rounded-xl border border-hairline bg-surface p-5">
      <div className="flex items-center justify-between">
        <div>
          <h2 className="flex items-center gap-2 text-sm font-semibold">
            <Sparkles className="h-4 w-4 text-accent" />
            Cleanup suggestions
          </h2>
          <p className="mt-0.5 text-xs text-ink-muted">
            AI analysis of aggregated statistics only — file names and contents are never shared
          </p>
        </div>
        {(aiStatus === 'done' || aiStatus === 'error') && (
          <button
            onClick={generateAIInsights}
            className="flex items-center gap-1.5 rounded-lg border border-hairline px-3 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised"
          >
            <RefreshCw className="h-3 w-3" />
            {aiStatus === 'error' ? 'Retry' : 'Regenerate'}
          </button>
        )}
      </div>

      {aiStatus === 'idle' || aiStatus === 'loading' ? (
        <div className="flex items-center justify-center gap-2.5 py-8 text-sm text-ink-muted">
          <Loader2 className="h-4 w-4 animate-spin" />
          Scan complete — generating suggestions in the background…
        </div>
      ) : aiStatus === 'unavailable' ? (
        <ApiKeyForm />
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
          setSaving(true); // host confirms via ApiKeyStatus, which resumes generation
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
        Stored encrypted on this PC (Windows DPAPI, tied to your Windows account) and only ever sent to OpenAI.
        Get a key at platform.openai.com, or manage it anytime from Settings in the top-right corner.
      </p>
    </div>
  );
}
