import { useSyncExternalStore } from 'react';
import { invoke } from '@tauri-apps/api/core';
import { BCCL_EMBEDDED } from '../bcclEmbedding';
import { synchronizeHostLanguage } from '../i18n';
import { readThemePreference, THEME_CHANGED_EVENT } from './themePreference';
import { isHostAppearance, readHostGlass, resolveWorkspaceTheme, type HostAppearance } from './hostAppearancePolicy';

let palette: HostAppearance | null = null;
export async function initializeHostAppearance(): Promise<void> {
  if (!BCCL_EMBEDDED) return;
  try {
    const initial: unknown = await invoke('bccl_host_appearance');
    if (isHostAppearance(initial)) { palette = initial; applyPalette(); }
  } catch { /* Periodic synchronization can recover a temporarily unavailable palette. */ }
}
const listeners = new Set<() => void>();
export function useHostAppearance() {
  return useSyncExternalStore(callback => { listeners.add(callback); return () => { listeners.delete(callback); }; }, () => palette);
}

function applyPalette() {
  const root = document.documentElement;
  if (!palette) return;
  synchronizeHostLanguage(palette.language);
  const preference = readThemePreference();
  root.toggleAttribute('data-bccl-host-theme', preference === 'system');
  root.style.setProperty('--bccl-host-background', palette.background);
  root.style.setProperty('--bccl-host-top', palette.top);
  root.style.setProperty('--bccl-host-bottom', palette.bottom);
  root.style.setProperty('--bccl-host-accent', palette.accent ?? palette.top);
  const glass = readHostGlass(palette.glass);
  root.toggleAttribute('data-bccl-glass', !!glass && glass.strength > 0);
  root.toggleAttribute('data-bccl-rim', !!glass?.border);
  root.toggleAttribute('data-bccl-capsule', !!glass?.capsule);
  if (glass) {
    root.style.setProperty('--bccl-glass', String(glass.strength));
    root.style.setProperty('--bccl-rim', glass.rim);
  }
  const theme = resolveWorkspaceTheme(preference, matchMedia('(prefers-color-scheme: dark)').matches, palette);
  root.dataset.theme = theme;
  root.style.colorScheme = theme;
}

export function startHostAppearanceSync(): () => void {
  if (!BCCL_EMBEDDED) return () => {};
  let active = true;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const poll = async () => {
    try {
      const next: unknown = await invoke('bccl_host_appearance');
      if (active && isHostAppearance(next) && JSON.stringify(next) !== JSON.stringify(palette)) {
        palette = next;
        applyPalette();
        listeners.forEach(notify => notify());
      }
    } catch { /* Retain the last palette while the launcher is updating it. */ }
    finally { if (active) timer = setTimeout(poll, 750); }
  };
  window.addEventListener(THEME_CHANGED_EVENT, applyPalette);
  const handleSystemLanguage = () => synchronizeHostLanguage(palette?.language);
  window.addEventListener('languagechange', handleSystemLanguage);
  void poll();
  return () => {
    active = false;
    if (timer) clearTimeout(timer);
    window.removeEventListener(THEME_CHANGED_EVENT, applyPalette);
    window.removeEventListener('languagechange', handleSystemLanguage);
  };
}
