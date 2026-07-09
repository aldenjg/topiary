// Utility functions for formatting and WebView2 bridge

export function formatBytes(bytes: number): string {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let size = bytes;
  let unitIndex = 0;

  while (size >= 1024 && unitIndex < units.length - 1) {
    size /= 1024;
    unitIndex++;
  }

  return `${size.toFixed(unitIndex === 0 ? 0 : 1)} ${units[unitIndex]}`;
}

export function formatNumber(num: number): string {
  return new Intl.NumberFormat().format(num);
}

export function formatDuration(ms: number): string {
  if (ms < 1000) return `${ms}ms`;
  if (ms < 60000) return `${(ms / 1000).toFixed(1)}s`;
  return `${Math.floor(ms / 60000)}m ${Math.floor((ms % 60000) / 1000)}s`;
}

export function cn(...classes: (string | undefined | null | false)[]): string {
  return classes.filter(Boolean).join(' ');
}

// WebView2 bridge functions
import type { FromWebMessage, ToWebMessage } from './types';

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage: (message: FromWebMessage) => void;
        addEventListener: (event: string, callback: (event: { data: ToWebMessage }) => void) => void;
      };
    };
  }
}

export function postMessage(message: FromWebMessage): void {
  if (window.chrome?.webview) {
    window.chrome.webview.postMessage(message);
  } else {
    console.log('WebView2 not available, message:', message);
  }
}

export function addMessageListener(callback: (message: ToWebMessage) => void): void {
  if (window.chrome?.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
      callback(event.data);
    });
  } else {
    console.log('WebView2 not available for message listening');
  }
}