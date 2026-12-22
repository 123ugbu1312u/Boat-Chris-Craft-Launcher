<script setup lang="ts">
import { getPageNodeId, getNodeTarget } from '@/utils/nodeTarget';
const targetNodeId = getPageNodeId();
import { computed, onMounted, reactive, ref } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import {
  ServerIcon,
  ControlPlatformIcon,
  BookIcon,
  LinkIcon,
  CloudDownloadIcon,
  RefreshIcon,
} from 'tdesign-icons-vue-next';
import { getSettings, updateSettings } from '@/api/settings';
import type { SettingsModel } from '@/api/model/settings';
import { changeUrl } from '@/router';
import { DOC_URLS } from '@/api/docs';
import { copyText } from '@/utils/clipboard';
import { useUpdateStore } from '@/store';
import { isInternalNetwork, generateRandomString } from '@/utils/tools';

const updateStore = useUpdateStore();

const loading = ref(false);
const submitLoading = ref(false);
const savedMode = ref(false);
const savedLinkKey = ref('');
const linkKeyChanged = computed(() => sysData.canManageNodeMode && sysData.isSlaveMode &&
  !sysData.linkKeyLocked && sysData.slaveLinkKey !== savedLinkKey.value);
const generateLinkKey = () => { sysData.slaveLinkKey = generateRandomString(32); };

const sysData = reactive<SettingsModel>({
  isSlaveMode: false,
  slaveLinkKey: '',
  canManageNodeMode: false,
  modeLocked: false,
  linkKeyLocked: false,
  allowNormalUserChangeUserName: true,
  allowNormalUserEditFrpConfig: true,
  allowNormalUserOfflineDownload: false,
  enableSsrfProtection: true,
  fireWallBanLocalAddr: false,
  openWebConsoleOnLaunch: true,
  neoForgeInstallerMirrors: 'MSL Mirrors',
  listenHost: 'localhost',
  listenPort: 1027,
  allowExternalAccess: false,
  isEmbeddedDaemon: false,
  oAuthMSLClientID: '',
  oAuthMSLClientSecret: '',
  downloadThreadCount: 5,
  enableCdnProxy: false,
  cdnProxyIpHeader: 'X-Forwarded-For',
  cdnProxySecretValue: '',
});

const mirrorOptions = [
  { label: '官方源 (较慢)', value: 'Official' },
  { label: 'MSL镜像源 (推荐)', value: 'MSL Mirrors' },
  { label: 'MSL镜像源 - 备用', value: 'MSL Mirrors Backup' },
];

const emit = defineEmits(['refresh']);
const isEmbeddedDaemon = computed(() => sysData.isEmbeddedDaemon);

const initData = async () => {
  loading.value = true;
  try {
    const sysRes = await getSettings(targetNodeId);
    Object.assign(sysData, sysRes);
    savedMode.value = sysRes.isSlaveMode ?? false;
    savedLinkKey.value = sysRes.slaveLinkKey ?? '';
    if (sysData.isEmbeddedDaemon) {
      sysData.fireWallBanLocalAddr = false;
      sysData.listenHost = 'localhost';
    }
  } catch (e: any) {
    MessagePlugin.error(e.message || '系统设置加载失败');
  } finally {
    loading.value = false;
  }
};

const onSysSubmit = async () => {
  submitLoading.value = true;
  try {
    if (sysData.isEmbeddedDaemon) {
      // 内置 Daemon 固定允许本机访问，并由“启用外部访问”控制监听范围。
      sysData.fireWallBanLocalAddr = false;
      sysData.listenHost = 'localhost';
    }
    const { isSlaveMode, slaveLinkKey, canManageNodeMode, modeLocked, linkKeyLocked, ...settings } = sysData;
    const payload: SettingsModel = settings;
    if (canManageNodeMode && !modeLocked && isSlaveMode !== savedMode.value) payload.isSlaveMode = isSlaveMode;
    if (canManageNodeMode && isSlaveMode && !linkKeyLocked && slaveLinkKey !== savedLinkKey.value)
      payload.slaveLinkKey = slaveLinkKey;
    await updateSettings(payload, targetNodeId);
    await initData();
    MessagePlugin.success(payload.slaveLinkKey !== undefined
      ? '配对密钥已更新，全部主节点配对已解除，请使用新密钥重新配对'
      : '系统设置保存成功');
  } catch (error: any) {
    MessagePlugin.error(error.message);
  } finally {
    submitLoading.value = false;
  }
};

const handleRefresh = () => {
  initData();
  emit('refresh'); // 触发父组件更新其他部分
};

defineExpose({ initData });

const callbackUrl = ref('');

onMounted(() => {
  callbackUrl.value = new URL('/oauth/callback', getNodeTarget(targetNodeId).baseUrl).toString();
});
</script>

<template>
  <div
    class="design-card relative flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm transition-all duration-300"
  >
    <t-loading :loading="loading" show-overlay>
      <div class="p-5 sm:p-6 sm:px-8">
        <div
          class="flex items-center justify-between mb-6 pb-4 border-b border-dashed border-zinc-200/70 dark:border-zinc-700/60"
        >
          <div class="flex items-center gap-3">
            <div
              class="w-1.5 h-5 bg-[var(--color-primary)] rounded-full shadow-[0_0_8px_var(--color-primary-light)] opacity-90"
            ></div>
            <h2 class="text-lg font-bold text-[var(--td-text-color-primary)] m-0 leading-none tracking-tight">
              系统偏好设置
            </h2>
          </div>
          <t-button variant="dashed" size="small" class="!bg-transparent" @click="handleRefresh">
            <template #icon><refresh-icon /></template>
            刷新数据
          </t-button>
        </div>

        <t-form ref="sysForm" :data="sysData" :label-width="140" label-align="left" @submit="onSysSubmit">
          <div class="flex items-center gap-3 mt-2 mb-6">
            <span class="text-xs font-extrabold text-[var(--td-text-color-secondary)] uppercase tracking-widest"
              >守护进程</span
            >
            <div class="h-px bg-zinc-200/60 dark:bg-zinc-700/60 flex-1"></div>
          </div>

          <t-form-item label="安装镜像源">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >选择在自动安装 NeoForge / Forge 时所使用的镜像源。</span
              >
            </template>
            <t-select v-model="sysData.neoForgeInstallerMirrors" :options="mirrorOptions" class="!w-full sm:!w-72" />
          </t-form-item>

          <t-form-item label="下载线程数量">
            <template #help>
              <div class="flex flex-col gap-1 mt-1">
                <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)]">
                  设置文件下载时的并行分块线程数量 (1-8，默认 5)。
                </span>
                <span
                  v-if="sysData.downloadThreadCount > 5"
                  class="text-[11px] font-bold text-amber-500 flex items-center gap-1"
                >
                  ⚠️ 提示：线程数量过大可能导致拒绝连接或下载中断！
                </span>
              </div>
            </template>
            <div class="flex items-center gap-4 w-full sm:w-80">
              <t-slider v-model="sysData.downloadThreadCount" :min="1" :max="8" :step="1" class="flex-1" />
              <span class="text-xs font-bold w-8 text-right text-[var(--td-text-color-primary)]">
                {{ sysData.downloadThreadCount }}
              </span>
            </div>
          </t-form-item>

          <div class="flex items-center gap-3 mt-8 mb-6">
            <span class="text-xs font-extrabold text-[var(--td-text-color-secondary)] uppercase tracking-widest"
              >网络与安全</span
            >
            <div class="h-px bg-zinc-200/60 dark:bg-zinc-700/60 flex-1"></div>
          </div>

          <t-form-item label="离线下载 SSRF 保护">
            <template #help>
              <span class="text-[11px] font-medium text-[var(--td-text-color-secondary)] mt-1 inline-block"
                >开启后将拦截任何指向局域网、云服务元数据的离线下载请求，强烈建议开启以确保安全。仅在您使用代理且导致下载误判失败时，才可酌情关闭此选项。</span
              >
            </template>
            <t-switch v-model="sysData.enableSsrfProtection" />
          </t-form-item>

          <div class="mt-8 pt-5 border-t border-dashed border-zinc-200/70 dark:border-zinc-700/60">
            <t-button
              theme="primary"
              type="submit"
              :loading="submitLoading"
              class="!h-10 !w-full sm:!w-auto sm:!px-10 !font-bold tracking-widest !rounded-xl shadow-md shadow-[var(--color-primary-light)]/40 hover:shadow-[var(--color-primary-light)]/60 transition-shadow"
            >
              保存系统设置
            </t-button>
          </div>
        </t-form>
      </div>
    </t-loading>
  </div>
</template>

<style scoped>
@reference "@/style/tailwind/index.css";
</style>
