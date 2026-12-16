<script setup lang="ts">
import { computed } from 'vue'
import FileGlyph from './FileGlyph.vue'

export interface MockItem {
  kind: 'folder' | 'doc' | 'pdf' | 'xls' | 'video' | 'app' | 'calc' | 'cmd' | 'code'
  title: string
  /** 需要高亮的字符区间 [start, end)，模拟产品的匹配高亮 */
  marks?: Array<[number, number]>
  subtitle: string
  running?: boolean
  meta?: string
}

const props = withDefaults(
  defineProps<{
    vars: Record<string, string>
    query?: string
    items?: MockItem[]
    selected?: number
    caret?: boolean
    glass?: boolean
    compact?: boolean
  }>(),
  { query: '', items: () => [], selected: 0, caret: true, glass: false, compact: false }
)

function segments(item: MockItem) {
  const chars = Array.from(item.title)
  const out: Array<{ text: string; hit: boolean }> = []
  const hit = new Array(chars.length).fill(false)
  for (const [s, e] of item.marks ?? []) {
    for (let i = s; i < e && i < chars.length; i++) hit[i] = true
  }
  for (let i = 0; i < chars.length; i++) {
    const last = out[out.length - 1]
    if (last && last.hit === hit[i]) last.text += chars[i]
    else out.push({ text: chars[i], hit: hit[i] })
  }
  return out
}

const badges = {
  app: '应用', folder: '目录', pdf: '文档', doc: '文档', xls: '文档',
  video: '视频', calc: '计算', cmd: '命令', code: '代码'
}
const rows = computed(() => props.items.map((item) => ({ item, parts: segments(item) })))
</script>

<template>
  <div class="lw" :class="{ glass, compact }" :style="vars" role="img" aria-label="SnapFind 搜索框界面演示">
    <div class="lw-specular" v-if="glass" aria-hidden="true" />
    <div class="lw-search">
      <svg class="lw-search-icon" viewBox="0 0 24 24" aria-hidden="true">
        <circle cx="10.5" cy="10.5" r="6.5" fill="none" stroke="currentColor" stroke-width="2" />
        <path d="m15.5 15.5 4.5 4.5" stroke="currentColor" stroke-width="2" stroke-linecap="round" />
      </svg>
      <div class="lw-query">
        <span v-if="query" class="lw-query-text">{{ query }}</span>
        <span v-else class="lw-placeholder">搜索文件、文件夹或应用</span>
        <span v-if="caret" class="lw-caret" aria-hidden="true" />
      </div>
      <span class="lw-scope" aria-hidden="true">⚙</span>
    </div>
    <div class="lw-divider" />
    <ul class="lw-list">
      <li v-for="(row, i) in rows" :key="row.item.title + i" class="lw-row" :class="{ active: i === selected }">
        <span class="lw-bar" aria-hidden="true" />
        <span class="lw-icon"><FileGlyph :kind="row.item.kind" /></span>
        <span class="lw-text">
          <span class="lw-title">
            <span class="lw-name">
              <template v-for="(p, j) in row.parts" :key="j">
                <mark v-if="p.hit">{{ p.text }}</mark>
                <template v-else>{{ p.text }}</template>
              </template>
            </span>
            <i v-if="row.item.running" class="lw-dot" title="运行中" />
            <span class="lw-badge" :class="row.item.kind">{{ badges[row.item.kind] }}</span>
          </span>
          <span class="lw-sub">{{ row.item.subtitle }}</span>
        </span>
        <span v-if="row.item.meta" class="lw-meta">{{ row.item.meta }}</span>
      </li>
    </ul>
    <div class="lw-footer">
      <span class="lw-keys">
        <kbd>↵</kbd><em>打开</em>
        <kbd>→ / Tab</kbd><em>动作</em>
        <span class="lw-keys-extra"><kbd>Ctrl+↵</kbd><em>定位</em></span>
        <kbd>Esc</kbd><em>隐藏</em>
      </span>
      <span class="lw-keys lw-keys-extra"><kbd>Alt+Space</kbd><em>呼出</em></span>
    </div>
  </div>
</template>

<style scoped>
.lw {
  position: relative;
  overflow: hidden;
  border-radius: var(--lw-radius);
  background: var(--lw-bg);
  color: var(--lw-text-1);
  font-family: 'Segoe UI Variable Text', 'Segoe UI', 'Microsoft YaHei UI', var(--vp-font-family-base);
  text-align: left;
  backdrop-filter: blur(28px) saturate(1.6);
  -webkit-backdrop-filter: blur(28px) saturate(1.6);
  box-shadow: 0 30px 70px -28px rgba(2, 8, 23, 0.55), 0 10px 24px -14px rgba(2, 8, 23, 0.35);
  transition: background-color 180ms ease, color 180ms ease;
}

.lw::after {
  content: '';
  position: absolute;
  inset: 0;
  border-radius: inherit;
  padding: 1px;
  background: linear-gradient(135deg, var(--lw-edge-a), var(--lw-edge-b) 50%, var(--lw-edge-c));
  -webkit-mask: linear-gradient(#000 0 0) content-box, linear-gradient(#000 0 0);
  -webkit-mask-composite: xor;
  mask-composite: exclude;
  pointer-events: none;
}

.lw-specular {
  position: absolute;
  inset: 0 0 auto;
  height: 70px;
  background: linear-gradient(180deg, rgba(255, 255, 255, 0.22), rgba(255, 255, 255, 0));
  pointer-events: none;
}

.lw-search {
  position: relative;
  display: flex;
  align-items: center;
  gap: 19px;
  height: 46px;
  margin: 10px;
  padding: 0 16px;
  border: 1px solid var(--lw-input-border);
  border-radius: 9px;
  background: var(--lw-input);
}

.lw-search-icon {
  width: 18px;
  height: 18px;
  flex: none;
  color: var(--lw-text-3);
}

.lw-query {
  display: flex;
  align-items: center;
  min-width: 0;
  flex: 1;
  font-size: 17px;
  white-space: nowrap;
  overflow: hidden;
}

.lw-query-text {
  overflow: hidden;
  text-overflow: ellipsis;
}

.lw-placeholder {
  overflow: hidden;
  text-overflow: ellipsis;
  font-size: 14.5px;
  color: var(--lw-text-3);
}

.lw-caret {
  width: 1.5px;
  height: 20px;
  margin-left: 1px;
  flex: none;
  background: var(--lw-accent);
  animation: lw-blink 1.05s steps(1) infinite;
}

.lw-scope {
  flex: none;
  color: var(--lw-text-2);
  font-size: 17px;
}

.lw-divider {
  height: 1px;
  background: var(--lw-divider);
}

.lw-list {
  list-style: none;
  margin: 0;
  padding: 9px 10px;
  min-height: 236px;
}

.lw-row {
  position: relative;
  display: flex;
  align-items: center;
  gap: 12px;
  height: 52px;
  margin: 0 !important;
  padding: 0 12px 0 10px;
  border-radius: 9px;
  transition: background-color 140ms ease;
}

.lw-row.active {
  background: var(--lw-selected);
}

.lw-bar {
  position: absolute;
  left: 3px;
  top: 16px;
  width: 3px;
  height: 20px;
  border-radius: 2px;
  background: var(--lw-accent);
  opacity: 0;
  transform: scaleY(0.4);
  transition: opacity 140ms ease, transform 180ms cubic-bezier(0.22, 1, 0.36, 1);
}

.lw-row.active .lw-bar {
  opacity: 1;
  transform: none;
}

.lw-icon {
  display: grid;
  place-items: center;
  width: 32px;
  height: 32px;
  flex: none;
  border-radius: 8px;
  background: var(--lw-icon-tile);
}

.lw-icon :deep(svg) { width: 26px; height: 26px; }
.lw-name { min-width: 0; overflow: hidden; text-overflow: ellipsis; }

.lw-text {
  display: flex;
  flex-direction: column;
  min-width: 0;
  flex: 1;
  gap: 2px;
}

.lw-title {
  display: flex;
  align-items: center;
  gap: 0;
  min-width: 0;
  font-size: 13.5px;
  font-weight: 600;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.lw-title mark {
  background: transparent;
  color: var(--lw-accent);
}

.lw-badge {
  flex: none;
  margin-left: 8px;
  padding: 0 6px;
  border: 1px solid color-mix(in srgb, currentColor 26%, transparent);
  border-radius: 4px;
  background: light-dark(#e3f5fc, #183b4c);
  color: light-dark(#1d586f, #99dbfa);
  font-size: 10px;
  font-weight: 600;
  line-height: 16px;
}
.lw-badge.app { color: light-dark(#1852a0, #9cc5ff); background: light-dark(#e8f1ff, #1c3454); }
.lw-badge.folder { color: light-dark(#834700, #ffce80); background: light-dark(#fff1d6, #493317); }
.lw-badge.video { color: light-dark(#7030a0, #ddb3ff); background: light-dark(#f4e9ff, #402354); }
.lw-badge.code { color: light-dark(#006153, #80e3cb); background: light-dark(#dbf5ee, #143e38); }
.lw-badge.calc { color: light-dark(#19633a, #91e0a6); background: light-dark(#e1f5e8, #1b402b); }
.lw-badge.cmd { color: light-dark(#5344a1, #bcb4ff); background: light-dark(#edeaff, #332d55); }

.lw-sub {
  overflow: hidden;
  font-size: 11.5px;
  color: var(--lw-text-2);
  white-space: nowrap;
  text-overflow: ellipsis;
}

.lw-meta {
  flex: none;
  font-size: 11px;
  color: var(--lw-text-3);
  font-variant-numeric: tabular-nums;
}

.lw-footer {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  height: 36px;
  padding: 0 16px;
  border-top: 1px solid var(--lw-divider);
  background: var(--lw-footer);
  font-size: 11px;
  color: var(--lw-text-3);
}

.lw-dot {
  margin-left: 6px;
  width: 7px;
  height: 7px;
  flex: none;
  border-radius: 50%;
  background: light-dark(#059669, #34d399);
}

.lw-keys {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  flex: none;
}

.lw-keys-extra {
  display: inline-flex;
  align-items: center;
  gap: 5px;
}

.lw-keys kbd {
  padding: 0 5px;
  border: 1px solid var(--lw-input-border);
  border-radius: 4px;
  background: var(--lw-input);
  font-family: inherit;
  font-size: 10px;
  line-height: 16px;
  color: var(--lw-text-1);
}

.lw-keys em {
  color: var(--lw-text-2);
  margin-right: 6px;
  font-style: normal;
}

.compact .lw-list {
  min-height: 0;
}

@keyframes lw-blink {
  50% {
    opacity: 0;
  }
}

@media (max-width: 560px) {
  .lw-search {
    height: 50px;
    gap: 16px;
    padding: 0 14px;
  }

  .lw-query {
    font-size: 15px;
  }

  .lw-row {
    height: 48px;
    padding: 0 10px 0 11px;
    gap: 10px;
  }

  .lw-bar {
    top: 14px;
  }

  .lw-icon {
    width: 28px;
    height: 28px;
  }

  .lw-meta,
  .lw-keys-extra,
  .lw-scope {
    display: none;
  }

  .lw-list {
    min-height: 0;
  }
}
</style>
