import { useState } from 'react';
import { useStore } from '../store';
import { Button } from './ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from './ui/card';
import { Progress } from './ui/progress';
import { formatBytes, formatNumber, formatDuration } from '../utils';
import { Play, Square, FolderOpen, Zap, CheckCircle2, AlertCircle, FileText } from 'lucide-react';
import { AIInsights } from './AIInsights';

export function Dashboard() {
  const [scanPath, setScanPath] = useState('C:\\');
  const [excludes] = useState<string[]>([]);
  const {
    isScanning,
    currentPath,
    scanEngine,
    progress,
    topFolders,
    byExtension,
    error,
    elapsedMs,
    startScan,
    cancelScan,
    openPath,
  } = useStore();

  const handleStartScan = () => {
    startScan(scanPath, excludes);
  };

  const handleCancelScan = () => {
    cancelScan();
  };

  return (
    <div className="min-h-screen bg-gradient-to-br from-background via-background to-muted/20 p-6 space-y-6">
      {/* Header */}
      <div className="flex items-center justify-between">
        <div>
          <div className="flex items-center gap-3">
            <div className="p-2 rounded-lg bg-primary/10">
              <Zap className="h-6 w-6 text-primary" />
            </div>
            <div>
              <h1 className="text-4xl font-bold bg-gradient-to-r from-foreground to-foreground/70 bg-clip-text text-transparent">
                Topiary
              </h1>
              <p className="text-muted-foreground">Lightning-fast disk space analyzer</p>
            </div>
          </div>
        </div>
      </div>

      {/* Scan Controls */}
      <Card>
        <CardHeader>
          <CardTitle>Scan Drive</CardTitle>
          <CardDescription>
            Analyze disk usage and find space-consuming files and folders
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-4">
          <div className="flex gap-4">
            <div className="flex-1">
              <label className="block text-sm font-medium mb-2">Path to scan</label>
              <input
                type="text"
                value={scanPath}
                onChange={(e) => setScanPath(e.target.value)}
                className="w-full px-3 py-2 border border-input rounded-md bg-background"
                placeholder="C:\"
                disabled={isScanning}
              />
            </div>
            <div className="flex items-end">
              {isScanning ? (
                <Button onClick={handleCancelScan} variant="destructive" className="gap-2">
                  <Square className="h-4 w-4" />
                  Cancel
                </Button>
              ) : (
                <Button onClick={handleStartScan} className="gap-2">
                  <Play className="h-4 w-4" />
                  Start Scan
                </Button>
              )}
            </div>
          </div>

          {/* Progress */}
          {isScanning && (
            <div className="space-y-2">
              <div className="flex justify-between items-center">
                <span className="text-sm text-muted-foreground">
                  Scanning...
                  {scanEngine && (
                    <span className="ml-2 px-2 py-0.5 text-xs rounded-full bg-primary/10 text-primary">
                      {scanEngine}
                    </span>
                  )}
                </span>
                <span className="text-sm text-muted-foreground">
                  {formatNumber(progress.filesScanned)} files ({formatNumber(Math.round(progress.filesPerSec))}/sec)
                </span>
              </div>
              <Progress value={undefined} className="animate-pulse" />
              <div className="text-xs text-muted-foreground">
                {currentPath && `Current: ${currentPath}`}
              </div>
            </div>
          )}

          {/* Error */}
          {error && (
            <div className="flex items-center gap-2 p-3 rounded-md bg-destructive/10 border border-destructive/20 text-destructive">
              <AlertCircle className="h-4 w-4" />
              <span>{error}</span>
            </div>
          )}

          {/* Completion */}
          {!isScanning && elapsedMs > 0 && (
            <div className="flex items-center gap-2 p-3 rounded-md bg-green-500/10 border border-green-500/20 text-green-600">
              <CheckCircle2 className="h-4 w-4" />
              <span>Scan completed in {formatDuration(elapsedMs)}</span>
            </div>
          )}
        </CardContent>
      </Card>

      {/* Results Grid */}
      {(topFolders.length > 0 || byExtension.length > 0) && (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
          {/* Top Folders */}
          <Card>
            <CardHeader>
              <CardTitle>Largest Folders</CardTitle>
              <CardDescription>
                Folders consuming the most disk space
              </CardDescription>
            </CardHeader>
            <CardContent>
              <div className="space-y-2">
                {topFolders.slice(0, 10).map((folder, index) => (
                  <div
                    key={folder.path}
                    className="flex items-center justify-between p-3 rounded-lg bg-muted/50 hover:bg-muted/80 transition-all hover:shadow-sm group cursor-pointer border border-transparent hover:border-primary/20"
                    onClick={() => openPath(folder.path)}
                  >
                    <div className="flex items-center gap-3 min-w-0 flex-1">
                      <div className="flex-shrink-0 w-8 h-8 rounded-full bg-primary/10 flex items-center justify-center text-xs font-semibold text-primary">
                        {index + 1}
                      </div>
                      <FolderOpen className="h-4 w-4 text-blue-500 flex-shrink-0" />
                      <div className="min-w-0 flex-1">
                        <div className="truncate text-sm font-medium group-hover:text-primary transition-colors">
                          {folder.path}
                        </div>
                        <div className="text-xs text-muted-foreground">
                          {formatNumber(folder.fileCount)} files
                        </div>
                      </div>
                    </div>
                    <div className="text-right flex-shrink-0">
                      <div className="text-sm font-semibold">
                        {formatBytes(folder.bytes)}
                      </div>
                    </div>
                  </div>
                ))}
              </div>
            </CardContent>
          </Card>

          {/* File Types */}
          <Card>
            <CardHeader>
              <CardTitle>File Types</CardTitle>
              <CardDescription>
                Storage usage by file extension
              </CardDescription>
            </CardHeader>
            <CardContent>
              <div className="space-y-2">
                {byExtension.slice(0, 10).map((ext, index) => (
                  <div
                    key={ext.extension}
                    className="flex items-center justify-between p-3 rounded-lg bg-muted/50 hover:bg-muted/80 transition-all border border-transparent hover:border-primary/20"
                  >
                    <div className="flex items-center gap-3">
                      <div className="flex-shrink-0 w-8 h-8 rounded-full bg-primary/10 flex items-center justify-center text-xs font-semibold text-primary">
                        {index + 1}
                      </div>
                      <FileText className="h-4 w-4 text-purple-500 flex-shrink-0" />
                      <div className="min-w-0 flex-1">
                        <div className="text-sm font-medium">
                          {ext.extension || '<no extension>'}
                        </div>
                        <div className="text-xs text-muted-foreground">
                          {formatNumber(ext.fileCount)} files
                        </div>
                      </div>
                    </div>
                    <div className="text-right flex-shrink-0">
                      <div className="text-sm font-semibold">
                        {formatBytes(ext.bytes)}
                      </div>
                    </div>
                  </div>
                ))}
              </div>
            </CardContent>
          </Card>
        </div>
      )}

      {/* Stats Summary */}
      {progress.filesScanned > 0 && (
        <Card>
          <CardHeader>
            <CardTitle>Scan Summary</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
              <div className="text-center p-4 rounded-lg bg-muted/30 border border-border/50">
                <div className="text-3xl font-bold text-primary mb-1">{formatNumber(progress.filesScanned)}</div>
                <div className="text-sm text-muted-foreground">Files Scanned</div>
              </div>
              <div className="text-center p-4 rounded-lg bg-muted/30 border border-border/50">
                <div className="text-3xl font-bold text-primary mb-1">{formatNumber(progress.dirsScanned)}</div>
                <div className="text-sm text-muted-foreground">Directories</div>
              </div>
              <div className="text-center p-4 rounded-lg bg-muted/30 border border-border/50">
                <div className="text-3xl font-bold text-primary mb-1">{formatBytes(progress.bytesTotal)}</div>
                <div className="text-sm text-muted-foreground">Total Size</div>
              </div>
              <div className="text-center p-4 rounded-lg bg-muted/30 border border-border/50">
                <div className="text-3xl font-bold text-primary mb-1">{formatNumber(Math.round(progress.filesPerSec))}</div>
                <div className="text-sm text-muted-foreground">Files/sec</div>
              </div>
            </div>
          </CardContent>
        </Card>
      )}

      {/* AI Insights */}
      <AIInsights />
    </div>
  );
}