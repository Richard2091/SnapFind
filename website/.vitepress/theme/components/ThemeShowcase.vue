<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useData, withBase } from 'vitepress'
import LauncherMock, { type MockItem } from './LauncherMock.vue'
import { paletteVars, productThemes } from './themes'

const { isDark } = useData()

// 默认展示液态玻璃；深浅色默认跟随站点，可单独切换
const activeId = ref('liquid-glass')
const mode = ref<'light' | 'dark'>(isDark.value ? 'dark' : 'light')
watch(isDark, (v) => (mode.value = v ? 'dark' : 'light'))

const active = computed(() => productThemes.find((t) => t.id === activeId.value) ?? productThemes[0])
const vars = computed(() => paletteVars(active.value, mode.value === 'dark'))
const backdrop = computed(() => active.value[mode.value].backdrop)

const items: MockItem[] = [
  { kind: 'folder', title: '设计稿', marks: [[0, 2]], subtitle: 'D:\\Work\\设计稿', badge: '收藏' },
  { kind: 'video', title: '设计评审录屏.mp4', marks: [[0, 2]], subtitle: 'D:\\Work\\会议\\2026-12', meta: '昨天' },
  { kind: 'pdf', title: '视觉设计规范 v3.pdf', marks: [[2, 4]], subtitle: 'D:\\Work\\设计稿\\规范', meta: '上周' }
]
</script>

<template>
  <section class="sf-section" id="themes">
    <div class="sf-container">
      <div class="sf-head-center">
        <span class="sf-eyebrow">主题</span>
        <h2 class="sf-section-title">四套内置主题，原生毛玻璃</h2>
        <p class="sf-section-lead">
          直接调用 Windows DWM 的 Mica 与 Acrylic 材质，随系统深浅色自动切换。<br />下方预览与产品使用同一套调色板。
        </p>
      </div>

      <div class="showcase">
        <div class="picker" role="radiogroup" aria-label="选择主题">
          <button
            v-for="t in productThemes"
            :key="t.id"
            role="radio"
            :aria-checked="t.id === activeId"
            class="pick"
            :class="{ on: t.id === activeId }"
            @click="activeId = t.id"
          >
            <span class="pick-sw" :style="paletteVars(t, mode === 'dark')"><i /></span>
            <span class="pick-text">
              <span class="pick-name">{{ t.label }}<em>{{ t.tag }}</em></span>
              <span class="pick-desc">{{ t.description }}</span>
            </span>
          </button>

          <div class="mode" role="radiogroup" aria-label="颜色模式">
            <button role="radio" :aria-checked="mode === 'light'" :class="{ on: mode === 'light' }" @click="mode = 'light'">浅色</button>
            <button role="radio" :aria-checked="mode === 'dark'" :class="{ on: mode === 'dark' }" @click="mode = 'dark'">深色</button>
          </div>
          <p class="hint">
            在 <code>settings.jsonc</code> 中设置 <code>"appearance.theme": "{{ active.id }}"</code>，或在设置中心「外观与主题」页一键切换。
            <a :href="withBase('/guide/themes')">主题文档 →</a>
          </p>
        </div>

        <div class="stage" :class="mode">
          <div class="wall" aria-hidden="true"><span class="w1" /><span class="w2" /><span class="w3" /></div>
          <Transition name="fade" mode="out-in">
            <div :key="active.id + mode" class="stage-win">
              <LauncherMock
                :vars="vars"
                query="设计"
                :items="items"
                :selected="0"
                :caret="false"
                :glass="active.id === 'liquid-glass'"
                :status="`${active.label} · ${backdrop} · ${mode === 'dark' ? '深色' : '浅色'}`"
                compact
              />
            </div>
          </Transition>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.showcase {
  display: grid;
  grid-template-columns: minmax(0, 380px) minmax(0, 1fr);
  gap: 32px;
  align-items: stretch;
  margin-top: 56px;
}

.picker {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.pick {
  display: flex;
  align-items: flex-start;
  gap: 14px;
  width: 100%;
  padding: 14px 16px;
  border: 1px solid transparent;
  border-radius: 14px;
  text-align: left;
  transition: background-color var(--sf-dur) var(--sf-ease), border-color var(--sf-dur) var(--sf-ease);
}

.pick:hover {
  background: var(--sf-muted-surface);
}

.pick.on {
  border-color: var(--sf-card-border-strong);
  background: var(--sf-card-bg);
  box-shadow: var(--sf-card-shadow);
}

.pick-sw {
  position: relative;
  display: block;
  flex: none;
  width: 40px;
  height: 40px;
  margin-top: 2px;
  border-radius: var(--lw-radius);
  background: var(--lw-bg);
  box-shadow: 0 0 0 1px var(--lw-edge-b);
}

.pick-sw i {
  position: absolute;
  left: 8px;
  right: 8px;
  top: 16px;
  height: 8px;
  border-radius: 3px;
  background: var(--lw-selected);
  box-shadow: inset 2px 0 0 var(--lw-accent);
}

.pick-text {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.pick-name {
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 15px;
  font-weight: 650;
  color: var(--vp-c-text-1);
}

.pick-name em {
  padding: 1px 7px;
  border-radius: 999px;
  background: var(--vp-c-brand-soft);
  color: var(--vp-c-brand-1);
  font-size: 11px;
  font-style: normal;
  font-weight: 600;
}

.pick-desc {
  font-size: 13px;
  line-height: 1.6;
  color: var(--vp-c-text-2);
}

.mode {
  display: flex;
  gap: 4px;
  width: fit-content;
  margin: 12px 0 0 16px;
  padding: 3px;
  border: 1px solid var(--sf-card-border);
  border-radius: 10px;
  background: var(--sf-muted-surface);
}

.mode button {
  height: 28px;
  padding: 0 14px;
  border-radius: 7px;
  font-size: 12.5px;
  font-weight: 600;
  color: var(--vp-c-text-2);
}

.mode button.on {
  background: var(--vp-c-bg);
  color: var(--vp-c-text-1);
  box-shadow: 0 0 0 1px var(--sf-card-border);
}

.hint {
  margin: 8px 16px 0;
  font-size: 12.5px;
  line-height: 1.7;
  color: var(--vp-c-text-3);
  text-wrap: pretty;
  word-break: keep-all;
  overflow-wrap: anywhere;
}

.hint code {
  padding: 1px 5px;
  border-radius: 5px;
  background: var(--sf-muted-surface);
  font-size: 0.92em;
  color: var(--vp-c-text-2);
}

.hint a {
  font-weight: 600;
  color: var(--vp-c-brand-1);
  text-decoration: none;
  white-space: nowrap;
}

.stage {
  position: relative;
  display: grid;
  place-items: center;
  min-height: 420px;
  overflow: hidden;
  padding: 40px;
  border: 1px solid var(--sf-card-border);
  border-radius: 24px;
  background: linear-gradient(135deg, #f1d7c3 0%, #c9d8f2 55%, #b8e3e0 100%);
  isolation: isolate;
}

.stage.dark {
  background: linear-gradient(135deg, #1e1530 0%, #0d1a33 55%, #0a2a2c 100%);
}

.wall {
  position: absolute;
  inset: 0;
  z-index: -1;
}

.wall span {
  position: absolute;
  border-radius: 50%;
  filter: blur(40px);
}

.w1 {
  width: 46%;
  height: 60%;
  left: 6%;
  top: 8%;
  background: #f59e0b;
  opacity: 0.35;
}

.w2 {
  width: 50%;
  height: 60%;
  right: -4%;
  bottom: -6%;
  background: #6366f1;
  opacity: 0.4;
}

.w3 {
  width: 28%;
  height: 36%;
  left: 44%;
  top: 18%;
  background: #14b8a6;
  opacity: 0.35;
}

.stage.dark .w1 {
  background: #a21caf;
  opacity: 0.32;
}

.stage.dark .w2 {
  background: #2563eb;
  opacity: 0.36;
}

.stage.dark .w3 {
  background: #0d9488;
  opacity: 0.3;
}

.stage-win {
  width: 100%;
  max-width: 600px;
}

.fade-enter-active,
.fade-leave-active {
  transition: opacity 180ms var(--sf-ease), transform 220ms var(--sf-ease);
}

.fade-enter-from,
.fade-leave-to {
  opacity: 0;
  transform: scale(0.985);
}

@media (max-width: 960px) {
  .showcase {
    grid-template-columns: minmax(0, 1fr);
  }

  .picker {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .mode,
  .hint {
    grid-column: 1 / -1;
  }
}

@media (max-width: 640px) {
  .showcase {
    gap: 20px;
    margin-top: 40px;
  }

  .picker {
    grid-template-columns: minmax(0, 1fr);
  }

  .pick {
    padding: 12px;
  }

  .pick-desc {
    display: none;
  }

  .stage {
    min-height: 0;
    padding: 22px 12px;
    border-radius: 18px;
  }
}
</style>
