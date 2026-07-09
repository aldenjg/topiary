import { useEffect } from 'react';
import { Sparkles, Loader2 } from 'lucide-react';
import { useStore } from '../store';
import { formatBytes } from '../utils';

const PRIORITY: Record<string, { label: string; color: string }> = {
  high: { label: 'High', color: 'var(--color-critical)' },
  medium: { label: 'Medium', color: '#fab219' },
  low: { label: 'Low', color: 'var(--color-ink-muted)' },
};

export function AIInsights() {
  const { aiInsights, isLoadingAIInsights, progress, isScanning, hasResults, generateAIInsights } = useStore();

  const ready = hasResults && progress.filesScanned > 0 && !isScanning;

  // Auto-generate once when a scan completes
  useEffect(() => {
    if (ready && aiInsights.length === 0 && !isLoadingAIInsights) {
      const timer = setTimeout(generateAIInsights, 500);
      return () => clearTimeout(timer);
    }
  }, [ready, aiInsights.length, isLoadingAIInsights, generateAIInsights]);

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
        {!isLoadingAIInsights && aiInsights.length === 0 && (
          <button
            onClick={generateAIInsights}
            className="rounded-lg border border-hairline px-3 py-1.5 text-xs text-ink-secondary transition-colors hover:bg-raised"
          >
            Generate
          </button>
        )}
      </div>

      {isLoadingAIInsights ? (
        <div className="flex items-center justify-center gap-2.5 py-8 text-sm text-ink-muted">
          <Loader2 className="h-4 w-4 animate-spin" />
          Analyzing your storage profile…
        </div>
      ) : aiInsights.length > 0 ? (
        <div className="mt-4 space-y-2.5">
          {aiInsights.map((insight, index) => {
            const priority = PRIORITY[insight.priority] ?? PRIORITY.medium;
            return (
              <div key={index} className="rounded-lg border border-hairline bg-raised/50 p-4">
                <div className="flex items-start justify-between gap-3">
                  <div className="text-sm font-medium">{insight.title}</div>
                  <div className="flex shrink-0 items-center gap-1.5 text-xs text-ink-muted">
                    <span className="h-1.5 w-1.5 rounded-full" style={{ backgroundColor: priority.color }} />
                    {priority.label}
                  </div>
                </div>
                <p className="mt-1 text-sm text-ink-secondary">{insight.description}</p>
                {insight.potentialSavingsGB > 0 && (
                  <div className="mt-2 text-xs font-medium text-good">
                    Could free up ~{formatBytes(insight.potentialSavingsGB * 1024 ** 3)}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      ) : (
        <p className="py-6 text-center text-sm text-ink-muted">
          No suggestions available. Set the <code className="font-mono text-xs">OPENAI_API_KEY</code> environment
          variable to enable AI analysis.
        </p>
      )}
    </section>
  );
}
