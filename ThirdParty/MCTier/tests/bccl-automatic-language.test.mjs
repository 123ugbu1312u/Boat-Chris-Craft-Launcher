import test from 'node:test';
import assert from 'node:assert/strict';
import { build } from 'esbuild';
import { fileURLToPath } from 'node:url';

async function fixture(embedded, stored, systemLanguage) {
  const values = new Map([['mctier_language', stored]]);
  const previousNavigator = Object.getOwnPropertyDescriptor(globalThis, 'navigator');
  const previousStorage = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
  Object.defineProperty(globalThis, 'navigator', { configurable: true, value: { language: systemLanguage } });
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: {
    getItem: key => values.get(key) ?? null,
    setItem: (key, value) => values.set(key, value),
  } });
  try {
    const result = await build({
      stdin: {
        contents: "export * from './index'; export { default } from './index'; export * from './lobby';",
        resolveDir: fileURLToPath(new URL('../src/i18n/', import.meta.url)), loader: 'ts',
      },
      bundle: true, format: 'esm', write: false,
      define: { 'import.meta.env.VITE_BCCL_EMBEDDED': JSON.stringify(embedded ? '1' : '0') },
      plugins: [{ name: 'headless-language', setup(builder) {
        builder.onResolve({ filter: /^(react-i18next|@tauri-apps\/api\/event)$/ }, args => ({ path: args.path, namespace: 'fixture' }));
        builder.onLoad({ filter: /.*/, namespace: 'fixture' }, ({ path }) => ({ contents:
          path === 'react-i18next'
            ? "export const initReactI18next = {type:'3rdParty',init(){}};"
            : 'export async function emit() {}'
        }));
      } }],
    });
    const api = await import(`data:text/javascript,${encodeURIComponent(result.outputFiles[0].text)}#${Math.random()}`);
    return { api, values, close() {
      if (previousNavigator) Object.defineProperty(globalThis, 'navigator', previousNavigator);
      else delete globalThis.navigator;
      if (previousStorage) Object.defineProperty(globalThis, 'localStorage', previousStorage);
      else delete globalThis.localStorage;
    } };
  } catch (error) {
    if (previousNavigator) Object.defineProperty(globalThis, 'navigator', previousNavigator);
    if (previousStorage) Object.defineProperty(globalThis, 'localStorage', previousStorage);
    throw error;
  }
}

test('embedded Chinese launcher overrides both stored English and English WebView locale', async () => {
  const { api, values, close } = await fixture(true, 'en', 'en-US');
  try {
    api.synchronizeHostLanguage('zh-CN');
    assert.equal(api.getLanguage(), 'zh');
    assert.equal(api.getLanguagePreference(), 'system');
    assert.equal(values.get('mctier_language'), 'system');
    api.setLanguagePreference('en');
    assert.equal(api.getLanguage(), 'zh');
    assert.equal(api.tl('创建大厅', 'Create Lobby'), '创建大厅');
  } finally { close(); }
});

test('embedded language follows live launcher changes and falls back to Chinese for untranslated cultures', async () => {
  const { api, close } = await fixture(true, 'zh', 'zh-CN');
  try {
    for (const [culture, expected] of [['en-US', 'en'], ['zh-TW', 'zh-TW'], ['en-GB', 'en'], ['ja-JP', 'ja'], ['fr-FR', 'fr'], ['es-ES', 'es'], ['zh-CN', 'zh'], ['xx', 'zh']]) {
      api.synchronizeHostLanguage(culture);
      assert.equal(api.getLanguage(), expected);
    }
  } finally { close(); }
});

test('translated lobby labels and dynamic messages follow the host without a reload', async () => {
  const { api, close } = await fixture(true, 'en', 'zh-CN');
  try {
    for (const [culture, create] of [
      ['ja-JP', 'ロビーを作成'], ['fr-FR', 'Créer un salon'],
      ['es-ES', 'Crear sala'], ['zh-TW', '建立大廳'],
    ]) {
      api.synchronizeHostLanguage(culture);
      assert.equal(api.default.t('lobby.create'), create);
      assert.equal(api.tl('创建大厅', 'Create Lobby'), create);
      assert.match(api.tl('查看 {0}', 'View {0}', 'Map.zip'), /Map\.zip/);
      assert.match(api.default.t('roomTools.remaining', { count: 15 }), /15/);
    }
  } finally { close(); }
});

test('embedded mode uses system language when the launcher language is temporarily unavailable', async () => {
  const { api, close } = await fixture(true, 'en', 'zh-CN');
  try {
    assert.equal(api.getLanguage(), 'zh');
    api.synchronizeHostLanguage(undefined);
    assert.equal(api.getLanguage(), 'zh');
    navigator.language = 'en-GB';
    api.synchronizeHostLanguage(undefined);
    assert.equal(api.getLanguage(), 'en');
  } finally { close(); }
});

test('standalone language preferences remain independent of the launcher', async () => {
  const { api, close } = await fixture(false, 'en', 'zh-CN');
  try {
    assert.equal(api.getLanguage(), 'en');
    api.synchronizeHostLanguage('zh-CN');
    assert.equal(api.getLanguage(), 'en');
    api.setLanguagePreference('zh');
    assert.equal(api.getLanguage(), 'zh');
    assert.equal(api.getLanguagePreference(), 'zh');
  } finally { close(); }
});

test('lobby messages and known node labels follow the launcher without renaming custom nodes', async () => {
  const { api, close } = await fixture(true, 'zh', 'zh-CN');
  try {
    const busy = '大厅正在连接或已连接，请先退出当前大厅';
    for (const code of ['en-US', 'en-GB', 'es-ES', 'fr-FR', 'ja-JP', 'zh-TW']) {
      api.synchronizeHostLanguage(code);
      assert.notEqual(api.lobbyErrorText('Error: ' + busy), 'Error: ' + busy);
      assert.equal(api.lobbyErrorText('timeout'), 'timeout');
      assert.equal(api.displayNodeName('阿里云-上海', 'tcp://custom'), '阿里云-上海');
      for (const [name, address] of [
        ['阿里云-上海', 'tcp://8.133.218.210:25565'],
        ['青云香港节点', 'wss://mctiers.pmhs.top:443'],
        ['上海火山云', 'tcp://et1.fuis.top:11010'],
      ]) {
        if (!code.startsWith('zh')) assert.notEqual(api.displayNodeName(name, address), name);
      }
      assert.ok(!api.tl('系统默认下载目录（BCCL虚拟局域网联机）', 'System default download folder (BCCL Virtual LAN)').includes('虚拟局域网联机'));
    }
  } finally { close(); }
});
