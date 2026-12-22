<script setup lang="ts">
import { onMounted } from 'vue';
import { getPageNodeId } from '@/utils/nodeTarget';
const targetNodeId = getPageNodeId();
import { useWebpanelStore, useUserStore } from '@/store';

import WebPanelStyleCard from './components/WebPanelStyleCard.vue';
import WebPanelThemeCard from './components/WebPanelThemeCard.vue';
import PluginSlot from '@/components/PluginSlot.vue';

const webpanelStore = useWebpanelStore();
const userStore = useUserStore();

onMounted(() => {
  if (targetNodeId === 'local') webpanelStore.fetchSettings();
});
</script>

<template>
  <div class="settings-page">
    <t-space direction="vertical" size="large" style="width: 100%">
      <web-panel-style-card v-if="userStore.isAdmin && targetNodeId === 'local'" />
      <web-panel-theme-card v-if="userStore.isAdmin && targetNodeId === 'local'" />

      <t-alert
        v-if="targetNodeId !== 'local'"
        theme="info"
        message="此处显示所选子节点的插件设置。当前面板外观由主节点统一管理。"
      />
      <!--插件扩展区域 "settings-profile-bottom -->
      <plugin-slot name="settings-profile-bottom" />
    </t-space>
  </div>
</template>

<style scoped lang="less">
.settings-page {
  width: 100%;
}
</style>
