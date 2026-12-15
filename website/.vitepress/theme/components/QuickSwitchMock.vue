<script setup lang="ts">
import { computed } from 'vue'
import FileGlyph from './FileGlyph.vue'

/**
 * Quick Switch 演示：文件对话框 + 右侧贴靠侧边栏。
 * step 0 初始 → 1 悬停 → 2 点击 → 3 已跳转（文件名保留）→ 4 按下 Ctrl+G → 5 同步资源管理器当前 Tab
 */
const props = defineProps<{ vars: Record<string, string>; step: number }>()

interface Place {
  crumbs: string[]
  files: Array<{ kind: 'folder' | 'doc'; name: string; date: string }>
}

const places: Record<'docs' | 'delivery' | 'project', Place> = {
  docs: {
    crumbs: ['此电脑', '文档'],
    files: [
      { kind: 'folder', name: 'Office 自定义模板', date: '2026/3/18 9:12' },
      { kind: 'doc', name: '会议纪要.txt', date: '2026/11/2 16:40' },
      { kind: 'doc', name: '周报.txt', date: '2026/12/12 18:05' }
    ]
  },
  delivery: {
    crumbs: ['D:', 'Work', 'Orchid', '交付'],
    files: [
      { kind: 'folder', name: '第一期', date: '2026/10/8 11:20' },
      { kind: 'doc', name: '验收清单.txt', date: '2026/12/9 10:02' },
      { kind: 'doc', name: 'Orchid 交付稿（旧）.txt', date: '2026/12/1 21:47' }
    ]
  },
  project: {
    crumbs: ['D:', 'Projects', 'SnapFind'],
    files: [
      { kind: 'folder', name: 'docs', date: '2026/12/15 12:55' },
      { kind: 'folder', name: 'src', date: '2026/12/15 12:55' },
      { kind: 'doc', name: 'notes.txt', date: '2026/12/14 23:10' }
    ]
  }
}

const place = computed(() => (props.step >= 5 ? places.project : props.step >= 3 ? places.delivery : places.docs))

const groups = [
  {
    title: '已打开的文件夹',
    items: [
      { name: 'SnapFind', path: 'D:\\Projects\\SnapFind', badge: '当前 Tab' },
      { name: '交付', path: 'D:\\Work\\Orchid\\交付', badge: '打开' }
    ]
  },
  { title: '收藏夹', items: [{ name: '设计稿', path: 'D:\\设计稿', badge: '收藏' }] },
  { title: '最近 / 常用', items: [{ name: 'Downloads', path: 'C:\\Users\\Lin\\Downloads', badge: '常用' }] }
]

function rowState(name: string) {
  if (name === '交付' && props.step >= 1 && props.step <= 3) return props.step === 1 ? 'hover' : 'active'
  if (name === 'SnapFind' && props.step >= 4) return 'active'
  return ''
}

const toast = computed(() => {
  //   让分隔点跟随前文，窄屏换行时不会出现在行首
  if (props.step === 3) return '已跳转至 交付 · 原文件名已保留'
  if (props.step === 5) return '已同步至 SnapFind · 资源管理器当前 Tab'
  return ''
})
</script>

<template>
  <div class="qs" role="img" aria-label="Quick Switch 侧边栏贴靠在另存为对话框右侧的演示">
    <!-- 原生文件对话框（示意） -->
    <div class="dlg">
      <div class="dlg-title">
        <span class="dlg-app" aria-hidden="true" />
        <span>另存为</span>
        <span class="dlg-close" aria-hidden="true">✕</span>
      </div>
      <div class="dlg-bar">
        <span class="dlg-nav" aria-hidden="true">← → ↑</span>
        <div class="dlg-addr" :class="{ flash: step === 3 || step === 5 }">
          <template v-for="(c, i) in place.crumbs" :key="c + i">
            <span class="sep">›</span><span>{{ c }}</span>
          </template>
        </div>
        <div class="dlg-search">在 {{ place.crumbs[place.crumbs.length - 1] }} 中搜索</div>
      </div>
      <div class="dlg-body">
        <ul class="dlg-tree">
          <li>⭐ 快速访问</li>
          <li>🖥️ 桌面</li>
          <li>⬇️ 下载</li>
          <li :class="{ on: step < 3 }">📄 文档</li>
          <li>💻 此电脑</li>
        </ul>
        <div class="dlg-files">
          <div class="dlg-head"><span>名称</span><span>修改日期</span></div>
          <TransitionGroup name="file" tag="ul">
            <li v-for="f in place.files" :key="place.crumbs.join() + f.name">
              <span class="name"><FileGlyph :kind="f.kind" />{{ f.name }}</span>
              <span class="date">{{ f.date }}</span>
            </li>
          </TransitionGroup>
        </div>
      </div>
      <div class="dlg-foot">
        <label>文件名(N):</label>
        <div class="dlg-input keep" :class="{ glow: step === 3 || step === 5 }">Orchid 交付稿.txt</div>
        <label>保存类型(T):</label>
        <div class="dlg-input">文本文档(*.txt)</div>
        <div class="dlg-btns"><span class="primary">保存(S)</span><span>取消</span></div>
      </div>
    </div>

    <!-- SnapFind Quick Switch 侧边栏 -->
    <aside class="side" :style="vars">
      <div class="side-head">
        <span class="chip">Ctrl+G</span>
        <strong>Quick Switch</strong>
        <span class="mode">另存为</span>
      </div>
      <div class="side-search">筛选保存目录...</div>
      <div class="side-list">
        <section v-for="g in groups" :key="g.title">
          <h5>{{ g.title }}</h5>
          <div v-for="it in g.items" :key="it.path" class="side-row" :class="rowState(it.name)">
            <FileGlyph kind="folder" />
            <span class="txt">
              <span class="n">{{ it.name }}</span>
              <span class="p">{{ it.path }}</span>
            </span>
            <span class="b">{{ it.badge }}</span>
          </div>
        </section>
      </div>
      <Transition name="toast">
        <div v-if="toast" class="side-toast">{{ toast }}</div>
      </Transition>
      <div class="side-foot">点击快速跳转&nbsp;· 保留原文件名</div>
      <span class="pointer" :class="['s' + step]" aria-hidden="true" />
    </aside>

    <Transition name="keys">
      <div v-if="step === 4" class="keys" aria-hidden="true"><kbd>Ctrl</kbd><span>+</span><kbd>G</kbd></div>
    </Transition>
  </div>
</template>

<style scoped>
.qs {
  --dlg-bg: #f9f9fb;
  --dlg-bar: #f3f3f6;
  --dlg-line: rgba(15, 23, 42, 0.09);
  --dlg-text: #1f2937;
  --dlg-dim: #6b7280;
  --dlg-field: #ffffff;
  --dlg-sel: rgba(0, 103, 192, 0.1);

  position: relative;
  display: grid;
  grid-template-columns: minmax(0, 1fr) 236px;
  gap: 6px;
  max-width: 860px;
  margin: 0 auto;
  font-family: 'Segoe UI Variable Text', 'Segoe UI', 'Microsoft YaHei UI', var(--vp-font-family-base);
  text-align: left;
}

:global(.dark) .qs {
  --dlg-bg: #202227;
  --dlg-bar: #1b1d22;
  --dlg-line: rgba(255, 255, 255, 0.08);
  --dlg-text: #e5e7eb;
  --dlg-dim: #9ca3af;
  --dlg-field: #2a2d33;
  --dlg-sel: rgba(96, 205, 255, 0.12);
}

/* ---------- 对话框 ---------- */
.dlg {
  display: flex;
  flex-direction: column;
  overflow: hidden;
  border: 1px solid var(--dlg-line);
  border-radius: 8px;
  background: var(--dlg-bg);
  color: var(--dlg-text);
  font-size: 12px;
  box-shadow: 0 30px 70px -28px rgba(2, 8, 23, 0.5), 0 10px 24px -14px rgba(2, 8, 23, 0.3);
}

.dlg-title {
  display: flex;
  align-items: center;
  gap: 8px;
  height: 34px;
  padding: 0 12px;
  background: var(--dlg-bar);
  font-size: 12px;
}

.dlg-app {
  width: 14px;
  height: 14px;
  border-radius: 3px;
  background: linear-gradient(135deg, #60a5fa, #2563eb);
}

.dlg-close {
  margin-left: auto;
  color: var(--dlg-dim);
}

.dlg-bar {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 8px 10px;
  border-bottom: 1px solid var(--dlg-line);
}

.dlg-nav {
  flex: none;
  color: var(--dlg-dim);
  letter-spacing: 4px;
}

.dlg-addr {
  display: flex;
  align-items: center;
  gap: 5px;
  flex: 1;
  min-width: 0;
  height: 28px;
  padding: 0 10px;
  overflow: hidden;
  border: 1px solid var(--dlg-line);
  border-radius: 5px;
  background: var(--dlg-field);
  white-space: nowrap;
  transition: box-shadow 300ms ease;
}

.dlg-addr.flash {
  box-shadow: 0 0 0 2px var(--lw-accent, #0067c0) inset;
  animation: flash 900ms ease;
}

.dlg-addr .sep {
  color: var(--dlg-dim);
}

.dlg-search {
  flex: none;
  width: 150px;
  height: 28px;
  padding: 0 10px;
  overflow: hidden;
  border: 1px solid var(--dlg-line);
  border-radius: 5px;
  background: var(--dlg-field);
  color: var(--dlg-dim);
  line-height: 26px;
  white-space: nowrap;
  text-overflow: ellipsis;
}

.dlg-body {
  display: grid;
  grid-template-columns: 128px minmax(0, 1fr);
  min-height: 190px;
  flex: 1;
}

.dlg-tree {
  list-style: none;
  margin: 0;
  padding: 8px 6px;
  border-right: 1px solid var(--dlg-line);
}

.dlg-tree li {
  margin: 0;
  padding: 5px 8px;
  border-radius: 4px;
  white-space: nowrap;
}

.dlg-tree li.on {
  background: var(--dlg-sel);
}

.dlg-files {
  min-width: 0;
  padding: 6px 10px;
}

.dlg-head {
  display: flex;
  justify-content: space-between;
  padding: 4px 6px 6px;
  border-bottom: 1px solid var(--dlg-line);
  color: var(--dlg-dim);
}

.dlg-files ul {
  position: relative;
  list-style: none;
  margin: 0;
  padding: 4px 0 0;
}

.dlg-files li {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  margin: 0;
  padding: 5px 6px;
}

.dlg-files .name {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  min-width: 0;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}

.dlg-files .name :deep(svg) {
  width: 16px;
  height: 16px;
  flex: none;
}

.dlg-files .date {
  flex: none;
  color: var(--dlg-dim);
  font-variant-numeric: tabular-nums;
}

.dlg-foot {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr);
  align-items: center;
  gap: 8px 10px;
  padding: 12px 14px;
  border-top: 1px solid var(--dlg-line);
  background: var(--dlg-bar);
}

.dlg-foot label {
  color: var(--dlg-dim);
  white-space: nowrap;
}

.dlg-input {
  height: 28px;
  padding: 0 10px;
  overflow: hidden;
  border: 1px solid var(--dlg-line);
  border-radius: 5px;
  background: var(--dlg-field);
  line-height: 26px;
  white-space: nowrap;
  text-overflow: ellipsis;
  transition: box-shadow 300ms ease;
}

.dlg-input.glow {
  box-shadow: 0 0 0 2px rgba(34, 197, 94, 0.55) inset;
}

.dlg-btns {
  grid-column: 1 / -1;
  display: flex;
  justify-content: flex-end;
  gap: 8px;
}

.dlg-btns span {
  min-width: 76px;
  padding: 5px 12px;
  border: 1px solid var(--dlg-line);
  border-radius: 5px;
  background: var(--dlg-field);
  text-align: center;
}

.dlg-btns .primary {
  border-color: transparent;
  background: #0067c0;
  color: #fff;
}

/* ---------- 侧边栏 ---------- */
.side {
  position: relative;
  display: flex;
  flex-direction: column;
  min-width: 0;
  overflow: hidden;
  border-radius: 10px;
  background: var(--lw-bg);
  color: var(--lw-text-1);
  backdrop-filter: blur(28px) saturate(1.6);
  -webkit-backdrop-filter: blur(28px) saturate(1.6);
  box-shadow: 0 30px 70px -28px rgba(2, 8, 23, 0.5), 0 10px 24px -14px rgba(2, 8, 23, 0.3);
}

.side::after {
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

.side-head {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 12px 12px 8px;
  font-size: 12.5px;
}

.chip,
.mode {
  padding: 0 6px;
  border: 1px solid var(--lw-badge-border);
  border-radius: 5px;
  background: var(--lw-badge);
  color: var(--lw-accent);
  font-size: 10px;
  font-weight: 600;
  line-height: 17px;
}

.mode {
  margin-left: auto;
  border-radius: 999px;
}

.side-search {
  margin: 0 10px 6px;
  height: 30px;
  padding: 0 10px;
  border: 1px solid var(--lw-input-border);
  border-radius: 7px;
  background: var(--lw-input);
  color: var(--lw-text-3);
  font-size: 11.5px;
  line-height: 28px;
}

.side-list {
  flex: 1;
  padding: 0 6px;
}

.side-list h5 {
  margin: 8px 8px 4px;
  font-size: 10.5px;
  font-weight: 600;
  color: var(--lw-text-3);
}

.side-row {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 6px 8px;
  border-radius: 7px;
  transition: background-color 160ms ease, transform 160ms ease;
}

.side-row :deep(svg) {
  width: 18px;
  height: 18px;
  flex: none;
}

.side-row.hover {
  background: var(--lw-hover);
}

.side-row.active {
  background: var(--lw-selected);
}

.side-row .txt {
  display: flex;
  flex-direction: column;
  min-width: 0;
  flex: 1;
}

.side-row .n {
  font-size: 12px;
  font-weight: 600;
}

.side-row .p {
  overflow: hidden;
  font-size: 10.5px;
  color: var(--lw-text-2);
  white-space: nowrap;
  text-overflow: ellipsis;
}

.side-row .b {
  flex: none;
  font-size: 9.5px;
  font-weight: 600;
  color: var(--lw-accent);
}

.side-toast {
  margin: 6px 10px 0;
  padding: 7px 10px;
  border: 1px solid var(--lw-accent-border);
  border-radius: 7px;
  background: var(--lw-accent-soft);
  font-size: 11px;
}

.side-foot {
  margin-top: 8px;
  padding: 8px 12px;
  border-top: 1px solid var(--lw-divider);
  background: var(--lw-footer);
  font-size: 10.5px;
  color: var(--lw-text-3);
}

/* 鼠标指针 */
.pointer {
  position: absolute;
  left: 70%;
  top: 92%;
  width: 18px;
  height: 18px;
  opacity: 0;
  background: no-repeat center / contain
    url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'%3E%3Cpath d='M5 3l14 8-6 1.5L10 19z' fill='%23111827' stroke='%23fff' stroke-width='1.5' stroke-linejoin='round'/%3E%3C/svg%3E");
  transition: left 700ms cubic-bezier(0.22, 1, 0.36, 1), top 700ms cubic-bezier(0.22, 1, 0.36, 1), opacity 200ms ease,
    transform 120ms ease;
  pointer-events: none;
}

.pointer.s1,
.pointer.s2,
.pointer.s3 {
  left: 46%;
  top: 158px;
  opacity: 1;
}

.pointer.s2 {
  transform: scale(0.86);
}

.keys {
  position: absolute;
  left: 50%;
  bottom: -18px;
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 8px 12px;
  border: 1px solid rgba(255, 255, 255, 0.4);
  border-radius: 12px;
  background: rgba(15, 23, 42, 0.78);
  color: #f8fafc;
  font-size: 13px;
  transform: translateX(-50%);
  backdrop-filter: blur(10px);
}

.keys kbd {
  padding: 2px 10px;
  border: 1px solid rgba(255, 255, 255, 0.25);
  border-radius: 6px;
  background: rgba(255, 255, 255, 0.12);
  font-family: inherit;
  font-weight: 600;
}

.file-enter-active {
  transition: opacity 260ms ease, transform 260ms ease;
}

.file-leave-active {
  position: absolute;
  opacity: 0;
}

.file-enter-from {
  opacity: 0;
  transform: translateY(4px);
}

.toast-enter-active,
.toast-leave-active,
.keys-enter-active,
.keys-leave-active {
  transition: opacity 200ms ease, transform 220ms cubic-bezier(0.22, 1, 0.36, 1);
}

.toast-enter-from,
.toast-leave-to {
  opacity: 0;
  transform: translateY(4px);
}

.keys-enter-from,
.keys-leave-to {
  opacity: 0;
  transform: translate(-50%, 6px);
}

@keyframes flash {
  0% {
    box-shadow: 0 0 0 0 transparent inset;
  }
  30% {
    box-shadow: 0 0 0 2px var(--lw-accent, #0067c0) inset;
  }
}

@media (max-width: 767px) {
  .qs {
    grid-template-columns: minmax(0, 1fr) minmax(0, 46%);
    gap: 5px;
  }

  .dlg-body {
    grid-template-columns: minmax(0, 1fr);
  }

  .dlg-tree,
  .dlg-search,
  .dlg-nav,
  .dlg-files .date,
  .dlg-head span:last-child,
  .side-row .b,
  .side-row .p {
    display: none;
  }

  .dlg {
    font-size: 11px;
  }

  .dlg-foot {
    grid-template-columns: minmax(0, 1fr);
    gap: 4px;
    padding: 10px;
  }

  .dlg-btns span {
    min-width: 0;
    flex: 1;
  }

  .side-head strong {
    display: none;
  }

  .pointer.s1,
  .pointer.s2,
  .pointer.s3 {
    top: 150px;
  }

  /* 侧边栏在窄屏下很窄：短语只在空格与标点处换行 */
  .side-toast,
  .side-foot {
    word-break: keep-all;
    overflow-wrap: anywhere;
  }
}
</style>
