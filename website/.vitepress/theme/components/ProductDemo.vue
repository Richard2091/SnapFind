<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, shallowRef } from 'vue'
import { useData } from 'vitepress'
import LauncherMock, { type MockItem } from './LauncherMock.vue'
import QuickSwitchMock from './QuickSwitchMock.vue'
import { paletteVars, productThemes } from './themes'

const { isDark } = useData()
const vars = computed(() => paletteVars(productThemes[0], isDark.value))

type Tab = 'search' | 'qs'
const tab = ref<Tab>('search')
const userPicked = ref(false)

interface Scene {
  query: string
  items: MockItem[]
  status: string
}

const emptyItems: MockItem[] = [
  { kind: 'folder', title: 'Work', subtitle: 'D:\\Work', badge: '收藏' },
  { kind: 'code', title: 'SnapFind.sln', subtitle: 'D:\\Projects\\SnapFind', badge: '最近', meta: '刚刚' },
  { kind: 'folder', title: '设计稿', subtitle: 'D:\\设计稿', badge: '收藏' },
  { kind: 'app', title: 'Visual Studio Code', subtitle: '应用', meta: '常用' }
]

const scenes: Scene[] = [
  {
    query: 'zsjl',
    status: '首字母 zsjl → 张三简历 · 1.6 ms',
    items: [
      { kind: 'doc', title: '张三简历.docx', marks: [[0, 4]], subtitle: 'D:\\Work\\人事\\2026 校招', badge: '拼音', meta: '2 天前' },
      { kind: 'pdf', title: '张三简历（英文版）.pdf', marks: [[0, 4]], subtitle: 'D:\\Work\\人事\\2026 校招', meta: '上周' },
      { kind: 'xls', title: '掌上记录.xlsx', marks: [[0, 4]], subtitle: 'D:\\个人\\账本', meta: '3 月 2 日' },
      { kind: 'folder', title: '张三简历附件', marks: [[0, 4]], subtitle: 'D:\\Work\\人事\\2026 校招' }
    ]
  },
  {
    query: 'chongqing yh',
    status: '全拼 + 首字母混合 · 2.1 ms',
    items: [
      { kind: 'xls', title: '重庆银行报表.xlsx', marks: [[0, 4]], subtitle: 'D:\\Work\\财务\\2026Q3', badge: '多音字', meta: '昨天' },
      { kind: 'pdf', title: '重庆银行开户须知.pdf', marks: [[0, 4]], subtitle: 'D:\\下载', meta: '5 月 9 日' },
      { kind: 'folder', title: '重庆银行对账单', marks: [[0, 4]], subtitle: 'D:\\Work\\财务' }
    ]
  },
  {
    query: 'work\\合同 .pdf',
    status: '路径片段 + 扩展名过滤 · 1.2 ms',
    items: [
      { kind: 'pdf', title: '采购合同-终版.pdf', marks: [[7, 11]], subtitle: 'D:\\Work\\法务\\合同', meta: '1.2 MB' },
      { kind: 'pdf', title: '办公室租赁合同 2026.pdf', marks: [[12, 16]], subtitle: 'D:\\Work\\法务\\合同', meta: '860 KB' },
      { kind: 'pdf', title: '保密协议（双方盖章）.pdf', marks: [[10, 14]], subtitle: 'D:\\Work\\法务\\合同\\已归档', meta: '410 KB' }
    ]
  },
  {
    query: '=1920*1080/4',
    status: '内置计算器 · 回车复制结果',
    items: [{ kind: 'calc', title: '518400', subtitle: '= 1920*1080/4 · 回车复制结果', badge: '计算' }]
  },
  {
    query: '>diag',
    status: '系统命令 · 自诊断',
    items: [
      { kind: 'cmd', title: '>diag · 生成并复制系统自诊断报告', marks: [[0, 5]], subtitle: '查看 NTFS 卷状态、IPC 延迟、服务模式与运行摘要' }
    ]
  }
]

const query = ref('')
const items = shallowRef<MockItem[]>(emptyItems)
const selected = ref(0)
const status = ref('已就绪 · 索引服务已连接')

// Quick Switch 动画状态
const qsStep = ref(0)

const reduceMotion = ref(false)
const visible = ref(true)
let runId = 0
let observer: IntersectionObserver | undefined
const root = ref<HTMLElement>()

const sleep = (ms: number) => new Promise<void>((r) => setTimeout(r, ms))

async function waitVisible(id: number) {
  while (!visible.value && id === runId) await sleep(250)
}

async function playSearch(id: number) {
  for (const scene of scenes) {
    if (id !== runId) return
    await waitVisible(id)
    for (let i = 1; i <= scene.query.length; i++) {
      if (id !== runId) return
      query.value = scene.query.slice(0, i)
      await sleep(scene.query[0] === '=' || scene.query[0] === '>' ? 70 : 95)
    }
    items.value = scene.items
    status.value = scene.status
    selected.value = 0
    await sleep(1100)
    if (id !== runId) return
    if (scene.items.length > 1) {
      selected.value = 1
      await sleep(650)
      if (id !== runId) return
      selected.value = 0
    }
    await sleep(1500)
    if (id !== runId) return
    query.value = ''
    items.value = emptyItems
    status.value = '已就绪 · 索引服务已连接'
    await sleep(500)
  }
}

async function playQuickSwitch(id: number) {
  const timeline = [900, 900, 700, 2200, 1100, 2400]
  for (let step = 0; step < timeline.length; step++) {
    if (id !== runId) return
    await waitVisible(id)
    qsStep.value = step
    await sleep(timeline[step])
  }
}

async function loop(id: number) {
  while (id === runId) {
    if (tab.value === 'search') {
      await playSearch(id)
      if (id === runId && !userPicked.value) tab.value = 'qs'
    } else {
      await playQuickSwitch(id)
      if (id === runId && !userPicked.value) tab.value = 'search'
    }
  }
}

function showStatic() {
  query.value = scenes[0].query
  items.value = scenes[0].items
  status.value = scenes[0].status
  selected.value = 0
  qsStep.value = 3
}

function restart() {
  runId++
  query.value = ''
  items.value = emptyItems
  selected.value = 0
  qsStep.value = 0
  if (reduceMotion.value) {
    showStatic()
    return
  }
  void loop(runId)
}

function pick(next: Tab) {
  userPicked.value = true
  if (tab.value === next) return
  tab.value = next
  restart()
}

onMounted(() => {
  reduceMotion.value = window.matchMedia('(prefers-reduced-motion: reduce)').matches
  if (root.value && 'IntersectionObserver' in window) {
    observer = new IntersectionObserver(([entry]) => (visible.value = entry.isIntersecting), { threshold: 0.15 })
    observer.observe(root.value)
  }
  restart()
})

onBeforeUnmount(() => {
  runId++
  observer?.disconnect()
})
</script>

<template>
  <div ref="root" class="demo">
    <div class="demo-tabs" role="tablist" aria-label="演示内容">
      <button role="tab" :aria-selected="tab === 'search'" :class="{ on: tab === 'search' }" @click="pick('search')">
        搜索 · 拼音秒出
      </button>
      <button role="tab" :aria-selected="tab === 'qs'" :class="{ on: tab === 'qs' }" @click="pick('qs')">
        Quick Switch 侧边栏
      </button>
    </div>

    <div class="demo-stage" :class="{ dark: isDark }">
      <div class="wallpaper" aria-hidden="true">
        <span class="blob b1" /><span class="blob b2" /><span class="blob b3" />
      </div>

      <Transition name="swap" mode="out-in">
        <div v-if="tab === 'search'" key="search" class="stage-inner launcher">
          <div class="hotkey" aria-hidden="true"><kbd>Alt</kbd><span>+</span><kbd>Space</kbd><em>或连按两次 Ctrl 呼出</em></div>
          <LauncherMock :vars="vars" :query="query" :items="items" :selected="selected" :status="status" />
        </div>
        <div v-else key="qs" class="stage-inner">
          <QuickSwitchMock :vars="vars" :step="qsStep" />
        </div>
      </Transition>
    </div>
    <p class="demo-note">交互演示 · 界面取自 SnapFind 默认主题，文件均为示例数据</p>
  </div>
</template>

<style scoped>
.demo {
  position: relative;
  width: 100%;
  max-width: 980px;
  margin: 0 auto;
}

.demo-tabs {
  display: flex;
  justify-content: center;
  gap: 4px;
  width: fit-content;
  margin: 0 auto 18px;
  padding: 4px;
  border: 1px solid var(--sf-card-border);
  border-radius: 12px;
  background: var(--sf-card-bg);
  backdrop-filter: blur(12px);
}

.demo-tabs button {
  height: 32px;
  padding: 0 14px;
  border-radius: 9px;
  font-size: 13px;
  font-weight: 600;
  color: var(--vp-c-text-2);
  transition: background-color var(--sf-dur) var(--sf-ease), color var(--sf-dur) var(--sf-ease);
}

.demo-tabs button:hover {
  color: var(--vp-c-text-1);
}

.demo-tabs button.on {
  background: var(--vp-c-bg);
  color: var(--vp-c-text-1);
  box-shadow: 0 1px 2px rgba(15, 23, 42, 0.08), 0 0 0 1px var(--sf-card-border);
}

.demo-stage {
  position: relative;
  overflow: hidden;
  padding: 56px 56px 60px;
  border: 1px solid var(--sf-card-border);
  border-radius: 24px;
  background: #dfe7f3;
  box-shadow: var(--sf-card-shadow);
  isolation: isolate;
}

.demo-stage.dark {
  background: #0b1220;
}

.wallpaper {
  position: absolute;
  inset: 0;
  z-index: -1;
  overflow: hidden;
}

.blob {
  position: absolute;
  border-radius: 50%;
  filter: blur(60px);
  opacity: 0.75;
}

.b1 {
  width: 60%;
  height: 80%;
  left: -12%;
  top: -20%;
  background: #7cb7f5;
}

.b2 {
  width: 55%;
  height: 75%;
  right: -10%;
  bottom: -30%;
  background: #a5b4fc;
}

.b3 {
  width: 35%;
  height: 50%;
  left: 40%;
  top: 30%;
  background: #67e8f9;
  opacity: 0.45;
}

.dark .b1 {
  background: #1d4ed8;
  opacity: 0.45;
}

.dark .b2 {
  background: #4338ca;
  opacity: 0.4;
}

.dark .b3 {
  background: #0891b2;
  opacity: 0.28;
}

.stage-inner {
  position: relative;
  margin: 0 auto;
}

.launcher {
  max-width: 720px;
}

.hotkey {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  margin-bottom: 18px;
  font-size: 12px;
  color: rgba(15, 23, 42, 0.62);
}

.dark .hotkey {
  color: rgba(226, 232, 240, 0.7);
}

.hotkey kbd {
  padding: 1px 8px;
  border: 1px solid rgba(255, 255, 255, 0.55);
  border-radius: 6px;
  background: rgba(255, 255, 255, 0.5);
  font-family: inherit;
  font-size: 11.5px;
  font-weight: 600;
  color: #0f172a;
  box-shadow: 0 1px 0 rgba(15, 23, 42, 0.12);
}

.dark .hotkey kbd {
  border-color: rgba(255, 255, 255, 0.14);
  background: rgba(255, 255, 255, 0.08);
  color: #e2e8f0;
}

.hotkey em {
  margin-left: 6px;
  font-style: normal;
}

.demo-note {
  margin: 12px 0 0;
  font-size: 12px;
  color: var(--vp-c-text-3);
  text-align: center;
}

.swap-enter-active,
.swap-leave-active {
  transition: opacity 220ms var(--sf-ease), transform 260ms var(--sf-ease);
}

.swap-enter-from {
  opacity: 0;
  transform: translateY(8px) scale(0.99);
}

.swap-leave-to {
  opacity: 0;
  transform: translateY(-6px) scale(0.99);
}

@media (max-width: 767px) {
  .demo-stage {
    padding: 28px 14px 30px;
    border-radius: 18px;
  }

  .hotkey em {
    display: none;
  }
}

@media (max-width: 420px) {
  .demo-tabs button {
    padding: 0 10px;
    font-size: 12.5px;
  }
}
</style>
