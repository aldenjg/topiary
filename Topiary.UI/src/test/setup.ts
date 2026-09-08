import type { FromWebMessage, ToWebMessage } from '../types';

/**
 * A stand-in for the WebView2 bridge. Installed before the store module is
 * imported so the store takes its "running in the desktop app" path, and so
 * every message the UI sends can be inspected.
 */
export interface FakeBridge {
  sent: FromWebMessage[];
  /** Delivers a host message to the UI, exactly as WebView2 would. */
  receive: (message: ToWebMessage) => void;
  reset: () => void;
}

const listeners: Array<(event: { data: ToWebMessage }) => void> = [];
const sent: FromWebMessage[] = [];

export const bridge: FakeBridge = {
  sent,
  receive: (message) => {
    for (const listener of listeners) listener({ data: message });
  },
  reset: () => {
    sent.length = 0;
  },
};

(window as unknown as { chrome: unknown }).chrome = {
  webview: {
    postMessage: (message: FromWebMessage) => {
      sent.push(message);
    },
    addEventListener: (_event: string, callback: (event: { data: ToWebMessage }) => void) => {
      listeners.push(callback);
    },
  },
};
