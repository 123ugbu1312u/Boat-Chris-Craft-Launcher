import { useEffect, useSyncExternalStore } from 'react';
import { invoke } from '@tauri-apps/api/core';
import { getCurrentWindow } from '@tauri-apps/api/window';
import { BCCL_EMBEDDED } from './bcclEmbedding';

let active = !BCCL_EMBEDDED;
const subscribers = new Set<() => void>();
export function useWorkspaceActive() {
  return useSyncExternalStore(callback => { subscribers.add(callback); return () => { subscribers.delete(callback); }; }, () => active);
}

export function startWorkspaceActivitySync(): () => void {
  if (!BCCL_EMBEDDED || getCurrentWindow().label !== 'main') return () => {};
  let disposed = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let visibilityVersion = 0;
  const update = (next: boolean) => {
    document.documentElement.toggleAttribute('data-bccl-workspace-active', next);
    if (next === active) return;
    active = next;
    subscribers.forEach(callback => callback());
  };
  const onVisibilityChanged = (event: Event) => {
    const next = (event as CustomEvent<unknown>).detail;
    if (typeof next !== 'boolean') return;
    visibilityVersion += 1;
    update(next);
  };
  const poll = async () => {
    const version = visibilityVersion;
    try {
      const next = await invoke<boolean>('bccl_workspace_active');
      if (!disposed && version === visibilityVersion && typeof next === 'boolean') update(next);
    } catch { /* Retain state while the native host is changing pages. */ }
    finally { if (!disposed) timer = setTimeout(poll, 250); }
  };
  window.addEventListener('bccl-workspace-visibility', onVisibilityChanged);
  void poll();
  return () => {
    disposed = true;
    window.removeEventListener('bccl-workspace-visibility', onVisibilityChanged);
    if (timer) clearTimeout(timer);
  };
}

export function useWorkspaceReady(ready = true): void {
  useEffect(() => {
    if (!ready || !BCCL_EMBEDDED || getCurrentWindow().label !== 'main') return;
    let frame = requestAnimationFrame(() => { frame = requestAnimationFrame(reportReady); });
    // WebView can suspend animation frames when the native window is parked.
    const fallback = setTimeout(reportReady, 150);
    function reportReady() {
      cancelAnimationFrame(frame);
      clearTimeout(fallback);
      void invoke('bccl_workspace_ready').catch(error => console.warn('联机界面就绪通知失败:', error));
    }
    return () => { cancelAnimationFrame(frame); clearTimeout(fallback); };
  }, [ready]);
}
