<script setup lang="ts">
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
  settings.setThemeCustomized(true);
  settings.updateConfig({ mode: data.mode, brandTheme: data.accent, enableCustomTheme: false });
  document.documentElement.style.setProperty('--bccl-accent', data.accent);
}
onMounted(() => {
  host.addEventListener('message', applyTheme);
  host.postMessage('ready');
  tasks.fetchTasks();
});
onUnmounted(() => host.removeEventListener('message', applyTheme));
</script>

<template>
  <nav class="bccl-tabs" aria-label="开服器">
    <button v-for="[label, path] in tabs" :key="path"
      :class="{selected: !showSettings && (route.path === path || (path === '/instance/list' && /^\/instance\/(create|console|files)/.test(route.path)))}"
      @click="showSettings = false; changeUrl(path)">{{ label }}</button>
    <button :class="{selected: showSettings}" :aria-pressed="showSettings" @click="showSettings = !showSettings">设置</button>
    <span class="spacer" />
    <header-plugin-actions />
    <button title="后台任务" aria-label="后台任务" @click="showTasks = true">
      <t-badge :count="tasks.runningCount" dot><t-icon name="task" size="18px" /></t-badge>
    </button>
    <button title="刷新面板" aria-label="刷新面板" @click="() => $router.go(0)"><t-icon name="refresh" size="17px" /></button>
  </nav>
  <main v-show="!showSettings" class="mslx-webpanel-layout"><Content /></main>
  <section v-if="showSettings" class="server-settings" aria-label="开服器设置">
    <header>
      <t-icon name="setting" size="20px" />
      <strong>开服器设置</strong>
      <t-button variant="text" shape="square" aria-label="关闭设置" @click="showSettings = false"><t-icon name="close" /></t-button>
    </header>
    <div class="design-card">
      <div>
        <strong>独立的服务器窗口</strong>
        <p>关闭独立窗口即可回到启动器。</p>
      </div>
      <t-switch :value="detached" aria-label="独立的服务器窗口"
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
