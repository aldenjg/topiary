import { useEffect } from 'react';
import { useStore } from '../store';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from './ui/card';
import { Button } from './ui/button';
import { formatBytes } from '../utils';
import { Brain, Sparkles, Loader2, AlertCircle } from 'lucide-react';

const categoryIcons: Record<string, React.ReactNode> = {
  cache: <Sparkles className="h-4 w-4 text-orange-500" />,
  media: <Sparkles className="h-4 w-4 text-purple-500" />,
  development: <Sparkles className="h-4 w-4 text-yellow-500" />,
  system: <Sparkles className="h-4 w-4 text-red-500" />,
  documents: <Sparkles className="h-4 w-4 text-blue-500" />,
  other: <Sparkles className="h-4 w-4 text-gray-500" />,
};

const priorityColors: Record<string, string> = {
  high: 'border-red-500/50 bg-red-500/10',
  medium: 'border-yellow-500/50 bg-yellow-500/10',
  low: 'border-blue-500/50 bg-blue-500/10',
};

export function AIInsights() {
  const { 
    aiInsights, 
    isLoadingAIInsights, 
    progress, 
    isScanning,
    generateAIInsights 
  } = useStore();

  const hasScanData = progress.filesScanned > 0 && !isScanning;
  const hasInsights = aiInsights.length > 0;

  // Auto-generate insights when scan completes
  useEffect(() => {
    if (hasScanData && !hasInsights && !isLoadingAIInsights) {
      // Small delay to ensure scan is fully complete
      const timer = setTimeout(() => {
        generateAIInsights();
      }, 500);
      return () => clearTimeout(timer);
    }
  }, [hasScanData, hasInsights, isLoadingAIInsights, generateAIInsights]);

  if (!hasScanData) {
    return null;
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center justify-between">
          <div className="flex items-center gap-2">
            <Brain className="h-5 w-5 text-blue-500" />
            AI-Powered Insights
          </div>
          {!hasInsights && !isLoadingAIInsights && (
            <Button 
              onClick={generateAIInsights} 
              variant="outline" 
              size="sm"
              className="gap-2"
            >
              <Brain className="h-4 w-4" />
              Generate Insights
            </Button>
          )}
        </CardTitle>
        <CardDescription>
          Intelligent recommendations for smart storage management powered by OpenAI
        </CardDescription>
      </CardHeader>
      <CardContent>
        {isLoadingAIInsights ? (
          <div className="flex items-center justify-center py-8 gap-3 text-muted-foreground">
            <Loader2 className="h-5 w-5 animate-spin" />
            <span>Analyzing disk usage with AI...</span>
          </div>
        ) : hasInsights ? (
          <div className="space-y-4">
            {aiInsights.map((insight, index) => (
              <div
                key={index}
                className={`p-4 rounded-lg border transition-all hover:shadow-md ${
                  priorityColors[insight.priority] || priorityColors.medium
                }`}
              >
                <div className="flex items-start gap-3">
                  <div className="flex-shrink-0 mt-1">
                    {categoryIcons[insight.category] || categoryIcons.other}
                  </div>
                  <div className="flex-1 min-w-0">
                    <div className="flex items-start justify-between gap-2 mb-1">
                      <div className="font-semibold text-sm">{insight.title}</div>
                      {insight.priority === 'high' && (
                        <span className="px-2 py-0.5 text-xs font-medium rounded-full bg-red-500/20 text-red-400 border border-red-500/30">
                          High Priority
                        </span>
                      )}
                    </div>
                    <div className="text-sm text-muted-foreground mb-2">
                      {insight.description}
                    </div>
                    {insight.potentialSavingsGB > 0 && (
                      <div className="flex items-center gap-2 text-xs font-medium text-green-400 mt-2">
                        <span className="text-green-500">💡</span>
                        <span>Potential savings: {formatBytes(insight.potentialSavingsGB * 1024 * 1024 * 1024)}</span>
                      </div>
                    )}
                  </div>
                </div>
              </div>
            ))}
          </div>
        ) : (
          <div className="flex flex-col items-center justify-center py-8 gap-3 text-muted-foreground">
            <AlertCircle className="h-8 w-8 text-muted-foreground/50" />
            <p className="text-sm">No insights available. Click "Generate Insights" to analyze your disk usage.</p>
            <p className="text-xs text-muted-foreground/70">
              Note: OpenAI API key required. Set OPENAI_API_KEY environment variable.
            </p>
          </div>
        )}
      </CardContent>
    </Card>
  );
}
