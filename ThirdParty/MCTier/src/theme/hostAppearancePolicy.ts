import type { EffectiveTheme, ThemePreference } from './themePreference';

export interface HostAppearance {
  theme: EffectiveTheme;
  language?: string;
  accent?: string;
  background: string;
  top: string;
  bottom: string;
  glass?: unknown;
  wallpaper?: {
    detached: boolean;
    path: string;
    video: boolean;
    opacity: number;
    blur: number;
    fit: 'cover' | 'fill' | 'tile';
    left: number;
    top: number;
    width: number;
    height: number;
    position: number;
    timestamp: number;
    playing: boolean;
  };
}

export interface HostGlass {
  strength: number;
  rim: string;
  border: boolean;
  capsule: boolean;
}

export function readHostGlass(value: unknown): HostGlass | null {
  if (!value || typeof value !== 'object') return null;
  const { strength, rim, border, capsule } = value as Record<string, unknown>;
  if (typeof strength !== 'number' || !(strength >= 0 && strength <= 1)) return null;
  if (typeof rim !== 'string' || !/^#[\da-f]{6}$/i.test(rim)) return null;
  return { strength, rim, border: border === true, capsule: capsule === true };
}

export function isHostAppearance(value: unknown): value is HostAppearance {
  if (!value || typeof value !== 'object') return false;
  const palette = value as Record<string, unknown>;
  return (palette.theme === 'light' || palette.theme === 'dark') &&
    ['background', 'top', 'bottom', ...(palette.accent === undefined ? [] : ['accent'])].every(key => typeof palette[key] === 'string' && /^#[\da-f]{6}$/i.test(palette[key] as string));
}

export function resolveWorkspaceTheme(preference: ThemePreference, systemDark: boolean, host: HostAppearance | null): EffectiveTheme {
  return preference === 'system' ? host?.theme ?? (systemDark ? 'dark' : 'light') : preference;
}
