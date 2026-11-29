// C# (WebView2) bilan aloqa. So'rov: {id, method, args} → javob: {id, ok, result | error}.
// C# o'zi yuboradigan hodisalar: {event, data}. WebView2 tashqarisida (brauzerda ishlab chiqish) — sinov rejimi.

import { createMock } from './mock';
import type { ShellState } from './types';

interface WebView2 {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (e: { data: unknown }) => void): void;
}

/** Photino (macOS WKWebView): faqat matnli xabarlar. */
interface PhotinoExternal {
  sendMessage(message: string): void;
  receiveMessage(callback: (message: string) => void): void;
}

declare global {
  interface Window {
    chrome?: { webview?: WebView2 };
  }
}

/** Photino ni WebView2 ko'rinishiga keltiradi (JSON matn ↔ obyekt). */
function photinoAdapter(ext: PhotinoExternal): WebView2 {
  return {
    postMessage: (m) => ext.sendMessage(JSON.stringify(m)),
    addEventListener: (_type, listener) => ext.receiveMessage((s) => {
      try { listener({ data: JSON.parse(s) }); } catch { /* buzuq xabar */ }
    }),
  };
}

const photino = (window as unknown as { external?: Partial<PhotinoExternal> }).external;

export type EventHandler = (data: unknown) => void;

export interface Bridge {
  readonly isMock: boolean;
  call<T = unknown>(method: string, args?: Record<string, unknown>): Promise<T>;
  on(event: string, handler: EventHandler): () => void;
}

interface Reply {
  id?: number;
  ok?: boolean;
  result?: unknown;
  error?: string;
  event?: string;
  data?: unknown;
}

function createWebViewBridge(webview: WebView2): Bridge {
  let next = 1;
  const pending = new Map<number, { resolve: (v: unknown) => void; reject: (e: Error) => void }>();
  const handlers = new Map<string, Set<EventHandler>>();

  webview.addEventListener('message', (e) => {
    const msg = e.data as Reply;
    if (!msg || typeof msg !== 'object') return;
    if (typeof msg.event === 'string') {
      handlers.get(msg.event)?.forEach((h) => h(msg.data));
      return;
    }
    if (typeof msg.id !== 'number') return;
    const p = pending.get(msg.id);
    if (!p) return;
    pending.delete(msg.id);
    if (msg.ok) p.resolve(msg.result);
    else p.reject(new Error(msg.error || 'Noma\'lum xato'));
  });

  return {
    isMock: false,
    call<T>(method: string, args: Record<string, unknown> = {}) {
      const id = next++;
      return new Promise<T>((resolve, reject) => {
        pending.set(id, { resolve: resolve as (v: unknown) => void, reject });
        webview.postMessage({ id, method, args });
      });
    },
    on(event, handler) {
      if (!handlers.has(event)) handlers.set(event, new Set());
      handlers.get(event)!.add(handler);
      return () => handlers.get(event)?.delete(handler);
    },
  };
}

export const bridge: Bridge = window.chrome?.webview
  ? createWebViewBridge(window.chrome.webview)
  : typeof photino?.sendMessage === 'function' && typeof photino.receiveMessage === 'function'
    ? createWebViewBridge(photinoAdapter(photino as PhotinoExternal))
    : createMock();

export const getState = () => bridge.call<ShellState>('state.get');
