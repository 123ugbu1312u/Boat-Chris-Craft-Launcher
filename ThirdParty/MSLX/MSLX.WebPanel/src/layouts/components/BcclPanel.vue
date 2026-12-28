<script setup lang="ts">
import { panelText, setPanelLanguage } from '@/locales/server';
import { onMounted, onUnmounted, ref } from 'vue';
import { useRoute } from 'vue-router';
import { changeUrl } from '@/router';
import { useSettingStore, useTaskStore } from '@/store';
import Content from './Content.vue';
import TaskDrawer from './TaskDrawer.vue';
import HeaderPluginActions from './HeaderPluginActions.vue';

const route = useRoute();
const settings = useSettingStore();
const tasks = useTaskStore();
const showTasks = ref(false);
const showSettings = ref(false);
const detached = ref(false);
const tabs = [
  ['服务端', '/instance/list'], ['概览', '/dashboard/base'], ['备份', '/instance/backup'],
  ['定时任务', '/instance/cron'],
];
const host = (window as any).chrome.webview;
function applyTheme({ data }: MessageEvent) {
  if (data?.type === 'server-window') {
    detached.value = data.detached;
    showSettings.value = false;
    return;
  }
  if (data?.type !== 'appearance') return;
  setPanelLanguage(data.language);
  settings.setThemeCustomized(true);
  settings.updateConfig({ mode: data.mode, brandTheme: data.accent, enableCustomTheme: false });
  document.documentElement.style.setProperty('--bccl-accent', data.accent);
  const glass = data.glass ?? {};
  const root = document.documentElement;
  root.toggleAttribute('data-bccl-glass', glass.strength > 0);
  root.toggleAttribute('data-bccl-rim', glass.border === true);
  root.toggleAttribute('data-bccl-capsule', glass.capsule === true);
  root.style.setProperty('--bccl-glass', String(glass.strength ?? 0));
  if (/^#[\da-f]{6}$/i.test(glass.rim)) root.style.setProperty('--bccl-rim', glass.rim);
}
onMounted(() => {
  host.addEventListener('message', applyTheme);
  host.postMessage('ready');
  tasks.fetchTasks();
});
onUnmounted(() => host.removeEventListener('message', applyTheme));
</script>

<template>
  <nav class="bccl-tabs" :aria-label="panelText('开服器')">
    <button v-for="[label, path] in tabs" :key="path"
      :class="{selected: !showSettings && (route.path === path || (path === '/instance/list' && /^\/instance\/(create|console|files)/.test(route.path)))}"
      @click="showSettings = false; changeUrl(path)">{{ panelText(label) }}</button>
    <button :class="{selected: showSettings}" :aria-pressed="showSettings" @click="showSettings = !showSettings">{{ panelText('设置') }}</button>
    <span class="spacer" />
    <header-plugin-actions />
    <button :title="panelText('后台任务')" :aria-label="panelText('后台任务')" @click="showTasks = true">
      <t-badge :count="tasks.runningCount" dot><t-icon name="task" size="18px" /></t-badge>
    </button>
    <button :title="panelText('刷新面板')" :aria-label="panelText('刷新面板')" @click="() => $router.go(0)"><t-icon name="refresh" size="17px" /></button>
  </nav>
  <main v-show="!showSettings" class="mslx-webpanel-layout"><Content /></main>
  <section v-if="showSettings" class="server-settings" :aria-label="panelText('开服器设置')">
    <header>
      <t-icon name="setting" size="20px" />
      <strong>{{ panelText('开服器设置') }}</strong>
      <t-button variant="text" shape="square" :aria-label="panelText('关闭设置')" @click="showSettings = false"><t-icon name="close" /></t-button>
    </header>
    <div class="design-card">
      <div>
        <strong>{{ panelText('独立的服务器窗口') }}</strong>
        <p>{{ panelText('关闭独立窗口即可回到启动器。') }}</p>
      </div>
      <t-switch :value="detached" :aria-label="panelText('独立的服务器窗口')"
        @change="host.postMessage(detached ? 'attach' : 'detach')" />
    </div>
  </section>
  <task-drawer v-model:visible="showTasks" />
</template>

<style>
html:has(.bccl-host), body:has(.bccl-host), #app:has(.bccl-host), .global-layout-bg.bccl-host {
  background: transparent !important;
  font-family: "Microsoft YaHei UI", sans-serif;
}
.bccl-host { color: var(--td-text-color-primary); }
.bccl-tabs {
  display: flex; align-items: center; gap: 3px; padding: 4px; margin-right: 8px;
  background: color-mix(in srgb, var(--td-bg-color-container) 58%, transparent);
  border: 1px solid color-mix(in srgb, var(--bccl-accent) 15%, transparent);
  border-radius: 15px; overflow-x: auto; scrollbar-width: none;
}
.bccl-tabs button {
  flex: none; display: inline-flex; align-items: center; gap: 3px; height: 32px;
  padding: 0 clamp(6px, 1.6vw, 18px); border-radius: 10px; font-size: 14px;
  cursor: pointer; transition: background-color .16s, color .16s;
}
.bccl-tabs button:hover { background: var(--td-bg-color-container-hover); }
.bccl-tabs button.selected {
  background: color-mix(in srgb, var(--bccl-accent) 14%, transparent);
  color: var(--bccl-accent); font-weight: 600;
}
.bccl-tabs .spacer { flex: 1; }
.server-settings { margin: 8px 8px 0 0; }
.server-settings header, .server-settings .design-card { display: flex; align-items: center; gap: 12px; }
.server-settings header { font-size: 16px; padding: 12px 4px; border-bottom: 1px solid var(--td-component-border); }
.server-settings header > .t-icon { color: var(--bccl-accent); }
.server-settings header button, .server-settings .t-switch { margin-left: auto; }
.server-settings .design-card { margin-top: 16px; border: 1px solid; padding: 16px; font-size: 14px; }
.server-settings p { margin: 4px 0 0; font-size: 12px; color: var(--td-text-color-secondary); }
.bccl-host .mslx-webpanel-layout { height: calc(100dvh - 42px); padding-top: 12px; box-sizing: border-box; }
.bccl-host .design-card {
  border-radius: 16px; box-shadow: none;
  border-color: color-mix(in srgb, var(--bccl-accent) 14%, transparent);
  background-color: color-mix(in srgb, var(--td-bg-color-container) 76%, transparent);
}
.bccl-host .t-button, .bccl-host .t-input { border-radius: 9px; }
/* The launcher's Glisse-style material, driven by its personalization settings. */
html[data-bccl-glass] :is(.design-card, .t-card, .t-dialog, .t-drawer__content-wrapper, .t-popup__content, .bccl-tabs) {
  background-color: color-mix(in srgb, var(--td-bg-color-container) calc(92% - 50% * var(--bccl-glass)), transparent) !important;
  background-image: linear-gradient(170deg, rgb(255 255 255 / 0.14), rgb(255 255 255 / 0) 45%, rgb(255 255 255 / 0.05));
  backdrop-filter: blur(calc(24px - 16px * var(--bccl-glass))) saturate(1.6);
}
html[data-bccl-glass] :is(.t-button:not(.t-button--variant-text), .t-input) {
  background-image: linear-gradient(170deg, rgb(255 255 255 / 0.18), rgb(255 255 255 / 0) 45%, rgb(255 255 255 / 0.06));
}
html[data-bccl-glass] :is(.t-slider__rail, .t-slider__track, .t-progress__bar, .t-progress__inner) {
  box-shadow: inset 0 1px rgb(255 255 255 / calc(.55 * var(--bccl-glass))),
              inset 0 -1px rgb(0 0 0 / calc(.28 * var(--bccl-glass)));
}
html[data-bccl-glass] .t-slider__button {
  background-image: linear-gradient(165deg, #fff9, transparent 44%, #0002 74%, #fff6);
}
html[data-bccl-glass] :is(.t-slider__button-wrapper, .t-slider__track) {
  transition-property: background-color, box-shadow;
}
html[data-bccl-glass][data-bccl-rim] :is(.design-card, .t-card, .t-dialog, .t-drawer__content-wrapper, .t-popup__content, .bccl-tabs, .t-button:not(.t-button--variant-text), .t-input) {
  border-color: transparent !important;
  box-shadow:
    inset 0 0 0 1px color-mix(in srgb, var(--bccl-rim, #fff) 26%, transparent),
    inset 1px 1px 0.5px color-mix(in srgb, var(--bccl-rim, #fff) 62%, transparent),
    inset -1px -1px 0.5px color-mix(in srgb, var(--bccl-rim, #fff) 30%, transparent);
}
html[data-bccl-capsule] :is(.bccl-host, .t-dialog, .t-drawer) :is(.t-button, .t-input), html[data-bccl-capsule] .bccl-tabs, html[data-bccl-capsule] .bccl-tabs button {
  border-radius: 999px;
}
@media (max-width: 510px) {
  .bccl-tabs button { padding-inline: 6px; font-size: 13px; }
  .bccl-tabs { gap: 1px; }
}
@media (max-width: 800px) {
  .bccl-host .design-card { padding: 14px; }
  .bccl-host .gap-6 { gap: 12px; }
  body:has(.bccl-host) .t-dialog { max-width: 95vw; }
}
</style>
