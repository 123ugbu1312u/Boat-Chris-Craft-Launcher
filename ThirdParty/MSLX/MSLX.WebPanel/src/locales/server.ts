import { computed, ref } from 'vue';
import english from 'tdesign-vue-next/es/locale/en_US';
import japanese from 'tdesign-vue-next/es/locale/ja_JP';
import traditional from 'tdesign-vue-next/es/locale/zh_TW';
import en from './en.json';
import ja from './ja.json';
import fr from './fr.json';
import es from './es.json';
import tw from './zh-TW.json';

const messages: Record<string, Record<string, string>> = { en, ja, fr, es, 'zh-TW': tw };
const language = ref('zh');

export function setPanelLanguage(code: string | undefined) {
  const id = code === 'zh-TW' ? code : code?.split('-')[0] ?? 'zh';
  language.value = Object.prototype.hasOwnProperty.call(messages, id) ? id : 'zh';
  document.documentElement.lang = code || 'zh-CN';
}

setPanelLanguage((window as Window & { bcclLanguage?: string }).bcclLanguage);

export function panelText(source: string, ...values: unknown[]): string {
  const dict = messages[language.value];
  const text = dict?.[source] ?? source;
  return values.length ? text.replace(/\{(\d+)\}/g, (_, index) => String(values[Number(index)])) : text;
}

export const panelLocale = computed(() => {
  switch (language.value) {
    case 'zh': return {};
    case 'zh-TW': return traditional;
    case 'ja': return japanese;
    case 'fr':
    case 'es': {
      const confirm = panelText('确定');
      const cancel = panelText('取消');
      return { ...english, dialog: { ...english.dialog, confirm, cancel },
        popconfirm: { ...english.popconfirm, confirm, cancel } };
    }
    default: return english;
  }
});
