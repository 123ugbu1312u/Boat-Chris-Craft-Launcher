/**
 * 多语言国际化（i18next + react-i18next）
 * - 默认跟随系统语言，匹配不到回退中文
 * - 内嵌模式跟随启动器语言，忽略历史手动设置
 * - 缺失翻译自动回退默认语言（zh）
 */

import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';
import { zh } from './zh';
import { en } from './en';
import ja from './ja.json';
import fr from './fr.json';
import es from './es.json';
import tw from './zh-TW.json';
import { BCCL_EMBEDDED } from '../bcclEmbedding';

const LANG_KEY = 'mctier_language';

const hostLocales = { ja, fr, es, 'zh-TW': tw };
export type AppLanguage = 'zh' | 'en' | keyof typeof hostLocales;
export type LanguagePreference = 'system' | 'zh' | 'en';
let hostLanguage: AppLanguage | null = null;

function resolveCulture(culture: string): AppLanguage {
  const code = culture.trim().toLowerCase();
  if (code === 'zh-tw') return 'zh-TW';
  const language = code.split('-')[0];
  return language === 'en' || language === 'fr' || language === 'es' || language === 'ja' ? language : 'zh';
}

function detectSystemLanguage(): AppLanguage {
  const sys = (navigator.language || 'zh').toLowerCase();
  return sys.startsWith('zh') ? 'zh' : 'en';
}

function readStoredPreference(): LanguagePreference {
  if (BCCL_EMBEDDED) return 'system';
  const saved = localStorage.getItem(LANG_KEY);
  return saved === 'zh' || saved === 'en' || saved === 'system' ? saved : 'system';
}

export function resolveLanguagePreference(preference: LanguagePreference): AppLanguage {
  if (BCCL_EMBEDDED) return hostLanguage ?? detectSystemLanguage();
  return preference === 'system' ? detectSystemLanguage() : preference;
}

/** The launcher publishes its resolved UI culture before the first embedded frame. */
export function synchronizeHostLanguage(culture: unknown): void {
  if (!BCCL_EMBEDDED) return;
  hostLanguage = typeof culture === 'string' && culture.trim()
    ? resolveCulture(culture)
    : null;
  const language = resolveLanguagePreference('system');
  if (i18n.language !== language) setLanguagePreference('system');
}

void i18n.use(initReactI18next).init({
  resources: {
    zh: { translation: zh },
    en: { translation: en },
    ja: { translation: ja.translation },
    fr: { translation: fr.translation },
    es: { translation: es.translation },
    'zh-TW': { translation: tw.translation },
  },
  lng: resolveLanguagePreference(readStoredPreference()),
  fallbackLng: 'zh',
  interpolation: { escapeValue: false },
});

/** 仅在本窗口应用语言（不广播事件），供覆盖窗口收到同步事件时调用 */
export function applyLanguageLocal(lang: string): void {
  void i18n.changeLanguage(resolveCulture(lang));
}

export function setLanguage(lang: 'zh' | 'en'): void {
  setLanguagePreference(lang);
}

export function setLanguagePreference(preference: LanguagePreference): void {
  if (BCCL_EMBEDDED) preference = 'system';
  localStorage.setItem(LANG_KEY, preference);
  const lang = resolveLanguagePreference(preference);
  applyLanguageLocal(lang);
  // 通知其它窗口（弹幕/HUD 等独立窗口）同步语言
  void import('@tauri-apps/api/event').then(({ emit }) => { void emit('mctier-lang-changed', lang); }).catch(() => {});
}

export function getLanguagePreference(): LanguagePreference {
  return readStoredPreference();
}

export function getLanguage(): AppLanguage {
  return resolveCulture(i18n.language);
}

/**
 * 轻量双语取词:直接传中/英文,按当前语言返回。
 * 用于尚未抽取为 key 的零散文案。组件需通过 useTranslation() 订阅以在切换语言时重渲染。
 */
export function tl(zh: string, en: string, ...values: unknown[]): string {
  const language = getLanguage();
  let text = language.startsWith('zh') ? zh : en;
  if (language !== 'en' && language !== 'zh') {
    const messages: Record<string, string> = hostLocales[language].inline;
    text = messages[zh] ?? text;
  }
  if (!language.startsWith('zh')) {
    text = text.replace(/BCCL虚拟局域网联机/g, language === 'ja' ? 'BCCL 仮想 LAN' : 'BCCL Virtual LAN');
  }
  return values.length ? text.replace(/\{(\d+)\}/g, (_, index) => String(values[Number(index)])) : text;
}

export default i18n;
