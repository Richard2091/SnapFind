<script setup lang="ts">
import { useData } from 'vitepress'
import type { SnapFindThemeConfig } from '../../config.mts'

defineProps<{ screen?: boolean }>()
const { theme } = useData<SnapFindThemeConfig>()
</script>

<template>
  <a class="nav-dl" :class="{ screen }" :href="theme.releases" target="_blank" rel="noopener">
    <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M8 2.5v8m0 0-3.2-3.2M8 10.5l3.2-3.2M3 13.5h10" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" /></svg>
    {{ theme.repo ? '下载' : '安装说明' }}
  </a>
</template>

<style scoped>
.nav-dl {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  height: 32px;
  margin-left: 16px;
  padding: 0 14px;
  border-radius: 999px;
  background: var(--vp-button-brand-bg);
  color: var(--vp-button-brand-text);
  font-size: 13.5px;
  font-weight: 600;
  white-space: nowrap;
  transition: background-color var(--sf-dur) var(--sf-ease);
}

.nav-dl:hover {
  background: var(--vp-button-brand-hover-bg);
  color: var(--vp-button-brand-hover-text);
}

.nav-dl svg {
  width: 15px;
  height: 15px;
}

.nav-dl.screen {
  justify-content: center;
  width: 100%;
  height: 44px;
  margin: 24px 0 0;
  font-size: 15px;
}

@media (max-width: 767px) {
  .nav-dl:not(.screen) {
    display: none;
  }
}
</style>
