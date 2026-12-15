<script setup lang="ts">
import { useData, withBase } from 'vitepress'
import ProductDemo from './ProductDemo.vue'
import type { SnapFindThemeConfig } from '../../config.mts'

const { theme } = useData<SnapFindThemeConfig>()
</script>

<template>
  <section class="hero">
    <div class="hero-glow" aria-hidden="true" />
    <div class="hero-grid" aria-hidden="true" />
    <div class="hero-copy">
      <a class="hero-pill" :href="withBase('/changelog')">
        <span class="dot" />
        <span>v0.9 预览版</span>
        <span class="sep" />
        <span>插件生态与 settings.jsonc 已上线</span>
        <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M6 3.5 10.5 8 6 12.5" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" /></svg>
      </a>
      <h1 class="hero-title">
        毫秒搜全盘，<br />
        <span class="accent">打字即达。</span>
      </h1>
      <p class="hero-lead">
        SnapFind 是免费开源的 Windows 效率启动器：双进程架构不卡死资源管理器，200&nbsp;万文件毫秒直达，原生中文拼音与<span class="nw">首字母——</span><wbr />Listary 的现代替代。
      </p>
      <div class="hero-actions">
        <a class="sf-btn sf-btn-primary" :href="theme.releases" target="_blank" rel="noopener">
          <svg viewBox="0 0 16 16" aria-hidden="true"><path fill="currentColor" d="M0 2.2 6.5 1.3v6.2H0zm7.3-1L16 0v7.5H7.3zM0 8.3h6.5v6.3L0 13.7zm7.3 0H16V16l-8.7-1.2z" /></svg>
          下载 Windows 版
        </a>
        <a class="sf-btn sf-btn-ghost" :href="withBase('/guide/getting-started')">
          阅读文档
          <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M6 3.5 10.5 8 6 12.5" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" /></svg>
        </a>
      </div>
      <p class="hero-meta">安装版 · 支持便携模式 &nbsp;|&nbsp; Windows 10 / 11 x64 &nbsp;|&nbsp; 完全免费</p>
    </div>
    <div class="hero-visual">
      <ProductDemo />
    </div>
  </section>
</template>

<style scoped>
.hero {
  position: relative;
  padding: 72px 24px 0;
  text-align: center;
}

.hero-glow {
  position: absolute;
  left: 50%;
  top: -260px;
  z-index: -1;
  width: min(1100px, 140vw);
  height: 720px;
  transform: translateX(-50%);
  background: radial-gradient(closest-side, var(--sf-glow), transparent 70%);
  pointer-events: none;
}

.hero-grid {
  position: absolute;
  inset: -64px 0 auto;
  z-index: -1;
  height: 620px;
  background-image: linear-gradient(var(--sf-hairline) 1px, transparent 1px),
    linear-gradient(90deg, var(--sf-hairline) 1px, transparent 1px);
  background-size: 56px 56px;
  mask-image: radial-gradient(ellipse 60% 70% at 50% 20%, #000 20%, transparent 75%);
  -webkit-mask-image: radial-gradient(ellipse 60% 70% at 50% 20%, #000 20%, transparent 75%);
  pointer-events: none;
}

.hero-copy {
  max-width: 820px;
  margin: 0 auto;
}

.hero-pill {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  max-width: 100%;
  height: 32px;
  padding: 0 12px 0 10px;
  border: 1px solid var(--sf-card-border-strong);
  border-radius: 999px;
  background: var(--sf-card-bg);
  color: var(--vp-c-text-2);
  font-size: 13px;
  font-weight: 500;
  text-decoration: none;
  backdrop-filter: blur(10px);
  transition: border-color var(--sf-dur) var(--sf-ease), color var(--sf-dur) var(--sf-ease);
}

.hero-pill:hover {
  border-color: var(--vp-c-brand-1);
  color: var(--vp-c-text-1);
}

.hero-pill .dot {
  width: 6px;
  height: 6px;
  flex: none;
  border-radius: 50%;
  background: var(--vp-c-brand-1);
  box-shadow: 0 0 0 3px var(--vp-c-brand-soft);
}

.hero-pill .sep {
  width: 1px;
  height: 12px;
  background: var(--sf-card-border-strong);
}

.hero-pill span:nth-child(4) {
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}

.hero-pill svg {
  width: 14px;
  height: 14px;
  flex: none;
}

.hero-title {
  margin: 28px 0 0;
  font-size: clamp(40px, 7.2vw, 76px);
  line-height: 1.06;
  font-weight: 750;
  letter-spacing: -0.035em;
  color: var(--vp-c-text-1);
}

.hero-title .accent {
  background: linear-gradient(180deg, var(--vp-c-brand-1), color-mix(in srgb, var(--vp-c-brand-1) 70%, var(--vp-c-text-1)));
  -webkit-background-clip: text;
  background-clip: text;
  color: transparent;
}

.hero-lead {
  max-width: 660px;
  margin: 24px auto 0;
  font-size: clamp(16px, 1.9vw, 19px);
  line-height: 1.75;
  color: var(--vp-c-text-2);
  text-wrap: balance;
  /* 只在标点与空格处换行，避免把“资源管理器”拆成两行；放不下时再兜底任意断行 */
  word-break: keep-all;
  overflow-wrap: anywhere;
}

.hero-lead .nw {
  white-space: nowrap;
}

.hero-actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 12px;
  margin-top: 36px;
}

.hero-actions .sf-btn {
  height: 48px;
  padding: 0 24px;
  font-size: 15.5px;
}

.hero-meta {
  margin: 16px 0 0;
  font-size: 13px;
  color: var(--vp-c-text-3);
}

.hero-visual {
  margin-top: 64px;
}

@media (max-width: 640px) {
  .hero {
    padding: 40px 16px 0;
  }

  .hero-pill span:nth-child(3),
  .hero-pill span:nth-child(4) {
    display: none;
  }

  .hero-title {
    margin-top: 22px;
  }

  .hero-actions {
    flex-direction: column;
    align-items: stretch;
    max-width: 320px;
    margin-left: auto;
    margin-right: auto;
  }

  .hero-visual {
    margin-top: 48px;
  }

  .hero-meta {
    line-height: 1.8;
  }
}
</style>
