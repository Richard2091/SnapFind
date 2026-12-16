<script setup lang="ts">
import { useData, withBase } from 'vitepress'
import type { SnapFindThemeConfig } from '../../config.mts'

const { theme } = useData<SnapFindThemeConfig>()
</script>

<template>
  <section class="sf-section cta-wrap">
    <div class="sf-container">
      <div class="cta">
        <div class="cta-glow" aria-hidden="true" />
        <img class="cta-logo sf-logo-light" :src="withBase('/logo-light.svg')" alt="" width="64" height="64" />
        <img class="cta-logo sf-logo-dark" :src="withBase('/logo-dark.svg')" alt="" width="64" height="64" />
        <h2 class="cta-title">按下 <kbd>Alt</kbd> + <kbd>Space</kbd>，从此不再翻文件夹</h2>
        <p class="cta-lead">也可以在「常规与热键」录制自己习惯的组合键，离开输入框即保存。</p>
        <div class="cta-actions">
          <a class="sf-btn sf-btn-primary" :href="theme.releases" target="_blank" rel="noopener">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path fill="currentColor" d="M0 2.2 6.5 1.3v6.2H0zm7.3-1L16 0v7.5H7.3zM0 8.3h6.5v6.3L0 13.7zm7.3 0H16V16l-8.7-1.2z" /></svg>
            {{ theme.repo ? '查看可下载版本' : '查看安装说明' }}
          </a>
          <a v-if="theme.repo" class="sf-btn sf-btn-ghost" :href="theme.repo" target="_blank" rel="noopener">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path fill="currentColor" d="m8 .9 2.2 4.5 4.9.7-3.6 3.5.9 4.9L8 12.2l-4.4 2.3.9-4.9L.9 6.1l4.9-.7z" /></svg>
            查看源码
          </a>
          <a class="sf-btn sf-btn-ghost" :href="withBase('/guide/config')">查看设置</a>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.cta-wrap {
  padding-bottom: 96px;
}

.cta {
  position: relative;
  display: flex;
  flex-direction: column;
  align-items: center;
  overflow: hidden;
  padding: 72px 32px;
  border: 1px solid var(--sf-card-border);
  border-radius: 28px;
  background: var(--sf-card-bg);
  box-shadow: var(--sf-card-shadow);
  text-align: center;
  isolation: isolate;
}

.cta-glow {
  position: absolute;
  left: 50%;
  bottom: -60%;
  z-index: -1;
  width: 120%;
  height: 120%;
  transform: translateX(-50%);
  background: radial-gradient(closest-side, var(--sf-glow), transparent 70%);
}

.cta-logo {
  width: 64px;
  height: 64px;
  border-radius: 16px;
  box-shadow: 0 16px 32px -14px rgba(0, 103, 192, 0.55);
}

.cta-title {
  max-width: 720px;
  margin: 28px 0 0;
  font-size: clamp(24px, 3.6vw, 38px);
  line-height: 1.3;
  font-weight: 700;
  letter-spacing: -0.02em;
  color: var(--vp-c-text-1);
  text-wrap: balance;
}

.cta-title kbd {
  display: inline-block;
  padding: 0 0.32em;
  border: 1px solid var(--sf-card-border-strong);
  border-bottom-width: 3px;
  border-radius: 0.26em;
  background: var(--vp-c-bg);
  font-family: inherit;
  font-size: 0.82em;
  font-weight: 650;
  line-height: 1.35;
}

.cta-lead {
  max-width: 640px;
  margin: 16px 0 0;
  text-wrap: balance;
  word-break: keep-all;
  overflow-wrap: anywhere;
  font-size: 16px;
  line-height: 1.75;
  color: var(--vp-c-text-2);
}

.cta-actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 12px;
  margin-top: 32px;
}

@media (max-width: 640px) {
  .cta-wrap {
    padding-bottom: 64px;
  }

  .cta {
    padding: 48px 20px;
    border-radius: 22px;
  }

  .cta-actions {
    flex-direction: column;
    align-self: stretch;
    max-width: 320px;
    margin-left: auto;
    margin-right: auto;
  }
}
</style>
