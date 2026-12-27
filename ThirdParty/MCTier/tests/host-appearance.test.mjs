import test from 'node:test';
import assert from 'node:assert/strict';
import { isHostAppearance, readHostGlass, resolveWorkspaceTheme } from '../src/theme/hostAppearancePolicy.ts';

test('glass settings from the launcher are range and colour checked', () => {
  const glass = { strength: 0.48, rim: '#39CC68', border: true, capsule: true };
  assert.deepEqual(readHostGlass(glass), glass);
  for (const value of [undefined, null, {}, { ...glass, strength: 2 }, { ...glass, strength: '1' }, { ...glass, rim: 'red; x' }])
    assert.equal(readHostGlass(value), null);
});

const light = { theme: 'light', background: '#F1F5FA', top: '#F5F8FC', bottom: '#DEEAF3' };
const dark = { ...light, theme: 'dark' };
test('automatic theme follows the launcher when Windows uses the opposite theme', () => {
  assert.equal(resolveWorkspaceTheme('system', true, light), 'light');
  assert.equal(resolveWorkspaceTheme('system', false, dark), 'dark');
});
test('explicit theme choices remain available and standalone falls back to Windows', () => {
  assert.equal(resolveWorkspaceTheme('light', true, dark), 'light');
  assert.equal(resolveWorkspaceTheme('dark', false, light), 'dark');
  assert.equal(resolveWorkspaceTheme('system', true, null), 'dark');
  assert.equal(resolveWorkspaceTheme('system', false, null), 'light');
});
test('host palettes accept only complete literal RGB colors and known themes', () => {
  assert.equal(isHostAppearance(light), true);
  assert.equal(isHostAppearance({ ...dark, accent: '#12AbEF' }), true);
  assert.equal(isHostAppearance({ ...light, accent: 'url(bad)' }), false);
  for (const value of [null, {}, { ...light, theme: 'system' }, { ...light, top: 'url(https://example.com)' }, { ...light, bottom: '#fff' }, { ...light, background: '#abcdef; color:red' }])
    assert.equal(isHostAppearance(value), false);
});
