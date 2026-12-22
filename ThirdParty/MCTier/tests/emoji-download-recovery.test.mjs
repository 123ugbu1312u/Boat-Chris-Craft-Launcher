import test from 'node:test';
import assert from 'node:assert/strict';
import { build } from 'esbuild';

const bundle = embedded => build({
  define: { 'import.meta.env.VITE_BCCL_EMBEDDED': JSON.stringify(embedded ? '1' : '0') },
  entryPoints: ['src/services/emoji/emojiLibrary.ts'], bundle: true, format: 'esm', write: false,
  plugins: [{ name: 'native-fixture', setup(b) {
    b.onResolve({ filter: /^(@tauri-apps\/api\/|\.\.\/chat\/imageData)/ }, args => ({ path: args.path, namespace: 'fixture' }));
    b.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents: args.path.endsWith('/core')
      ? 'export const invoke=(...a)=>globalThis.emojiFixture.invoke(...a); export const convertFileSrc=p=>`asset:${p}`;'
      : args.path.endsWith('/event')
        ? 'export const listen=(name,cb)=>globalThis.emojiFixture.listen(name,cb);'
        : 'export const fileToChatImageDataUrl=()=>null;' }));
  } }],
});
const bundled = await bundle(false);

test('BCCL shows the full offline catalog, downloads only after sending, and updates open views once', async () => {
  const embedded = await bundle(true);
  const calls = [];
  let finish;
  globalThis.emojiFixture = {
    listen: async () => () => {},
    invoke: async (command, args) => {
      assert.equal(command, 'sync_builtin_emoji');
      calls.push(args);
      if (!args?.afterSend) return [{ id: 'builtin-1f603', name: '1f603', path: 'cached.gif' }];
      return new Promise(resolve => { finish = resolve; });
    },
  };
  try {
    const api = await import(`data:text/javascript,${encodeURIComponent(embedded.outputFiles[0].text)}#send`);
    const items = await api.syncBuiltinEmojiItems();
    assert.equal(items.length, 566);
    assert.equal(items[0].name, '😀');
    assert.equal(items[0].dataUrl, '');
    api.prepareAnimationsAfterSend(items[1]);
    api.prepareAnimationsAfterSend({ ...items[0], builtin: false });
    assert.deepEqual(calls, [undefined]);
    const refreshed = new Promise(resolve => api.onBuiltinEmojiReady(resolve));
    api.prepareAnimationsAfterSend(items[0]);
    api.prepareAnimationsAfterSend(items[2]);
    assert.deepEqual(calls, [undefined, { afterSend: true }]);
    assert.equal(await api.syncBuiltinEmojiItems(), items);
    finish([{ id: items[0].id, name: '1f600', path: 'smile.gif' }]);
    await refreshed;
    const ready = await api.syncBuiltinEmojiItems();
    assert.equal(ready[0].dataUrl, 'asset:smile.gif');
    assert.equal(calls.length, 2);
  } finally { delete globalThis.emojiFixture; }
});

test('failed background download keeps text previews and retries on the next send only', async () => {
  const embedded = await bundle(true);
  let attempts = 0;
  globalThis.emojiFixture = {
    listen: async () => () => {},
    invoke: async (_, args) => {
      if (!args?.afterSend) return [];
      if (++attempts === 1) throw new Error('offline');
      return [{ id: 'builtin-1f600', name: '1f600', path: 'smile.gif' }];
    },
  };
  try {
    const api = await import(`data:text/javascript,${encodeURIComponent(embedded.outputFiles[0].text)}#retry`);
    const items = await api.syncBuiltinEmojiItems();
    assert.equal(attempts, 0);
    assert.ok(items.every(item => item.name && !item.dataUrl));
    api.prepareAnimationsAfterSend(items[0]);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(await api.syncBuiltinEmojiItems(), items);
    assert.equal(attempts, 1);
    const ready = new Promise(resolve => api.onBuiltinEmojiReady(resolve));
    api.prepareAnimationsAfterSend(items[0]);
    await ready;
    assert.equal(attempts, 2);
    assert.equal((await api.syncBuiltinEmojiItems())[0].dataUrl, 'asset:smile.gif');
  } finally { delete globalThis.emojiFixture; }
});

test('failed local extraction reports once without download retries', async () => {
  const progress = [], closedProgress = [];
  let emit, calls = 0, stopCount = 0, listenerCount = 0;
  globalThis.emojiFixture = {
    listen: async (_name, cb) => { listenerCount++; emit = cb; return () => stopCount++; },
    invoke: async () => {
      calls++;
      emit({ payload: { downloaded: 0, total: 5 } });
      throw new Error('内置表情资源包已损坏');
    },
  };
  try {
    const { syncBuiltinEmojiItems } = await import(`data:text/javascript,${encodeURIComponent(bundled.outputFiles[0].text)}`);
    const controller = new AbortController();
    const first = syncBuiltinEmojiItems(false, p => closedProgress.push(p), controller.signal);
    controller.abort();
    await assert.rejects(first, /内置表情资源包已损坏/);
    await assert.rejects(syncBuiltinEmojiItems(true, p => progress.push(p)), /内置表情资源包已损坏/);
    assert.equal(calls, 2);
    assert.equal(listenerCount, 2);
    assert.equal(stopCount, 2);
    assert.equal(closedProgress.length, 1);
    assert.ok(progress.some(p => p.error?.includes('内置表情资源包已损坏')));
  } finally {
    delete globalThis.emojiFixture;
  }
});

test('startup, chat and picker share one extraction and reuse the local index', async () => {
  let calls = 0, finish;
  globalThis.emojiFixture = {
    listen: async () => () => {},
    invoke: () => { calls++; return new Promise(resolve => { finish = resolve; }); },
  };
  try {
    const { syncBuiltinEmojiItems } = await import(`data:text/javascript,${encodeURIComponent(bundled.outputFiles[0].text)}#concurrent`);
    const pending = [syncBuiltinEmojiItems(), syncBuiltinEmojiItems(), syncBuiltinEmojiItems()];
    await Promise.resolve();
    assert.equal(calls, 1);
    finish([{ id: 'builtin-a', name: 'a', path: '/local/a.gif' }]);
    const results = await Promise.all(pending);
    assert.equal(results[0], results[1]);
    assert.equal(results[0], results[2]);
    assert.equal((await syncBuiltinEmojiItems())[0].dataUrl, 'asset:/local/a.gif');
    assert.equal(calls, 1);
  } finally { delete globalThis.emojiFixture; }
});
