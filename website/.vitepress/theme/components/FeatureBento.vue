<script setup lang="ts">
import { computed } from 'vue'
import { useData, withBase } from 'vitepress'
import { paletteVars, productThemes } from './themes'

const { isDark } = useData()
const swatches = computed(() => productThemes.map((t) => ({ id: t.id, label: t.label, vars: paletteVars(t, isDark.value) })))

const timeouts = [
  { k: '键鼠 Hook', v: '< 1 ms' },
  { k: '文件检索 IPC', v: '300 ms' },
  { k: 'UIA / Shell', v: '400 ms' },
  { k: '图标与元数据', v: '200 ms' }
]
</script>

<template>
  <section class="sf-section" id="features">
    <div class="sf-container">
      <div class="sf-head-center">
        <span class="sf-eyebrow">为什么是 SnapFind</span>
        <h2 class="sf-section-title">快，而且始终不卡</h2>
        <p class="sf-section-lead">从索引引擎到对话框跳转，每一层都按“绝不拖死你的电脑”来设计。</p>
      </div>

      <div class="bento">
        <!-- 1. 双进程 -->
        <article class="sf-card cell wide arch">
          <div class="cell-copy">
            <h3>双进程防假死架构</h3>
            <p>
              NTFS 索引运行在独立的后台服务进程，界面进程只负责渲染与交互。每个高危环节都有硬超时熔断；索引服务未连接或正在初扫时，应用、计算器与系统命令照常可用。
            </p>
          </div>
          <div class="arch-diagram" aria-hidden="true">
            <div class="node">
              <span class="node-name">SnapFind.Service</span>
              <span class="node-sub">索引服务 · 管理员 / SYSTEM</span>
              <span class="node-tag">USN 实时增量</span>
              <span class="node-tag">二进制快照冷启</span>
            </div>
            <div class="pipe">
              <span class="pipe-label">Named Pipe · 最小权限 ACL</span>
              <span class="pipe-line"><i /></span>
            </div>
            <div class="node">
              <span class="node-name">SnapFind.App</span>
              <span class="node-sub">界面进程 · 普通权限</span>
              <span class="node-tag">渐进式分批上屏</span>
              <span class="node-tag">插件熔断隔离</span>
            </div>
          </div>
          <ul class="timeouts">
            <li v-for="t in timeouts" :key="t.k"><span>{{ t.k }}</span><b>{{ t.v }}</b></li>
          </ul>
        </article>

        <!-- 2. 速度与拼音 -->
        <article class="sf-card cell speed">
          <div class="stat">
            <span class="stat-num">&lt; 10<small>ms</small></span>
            <span class="stat-label">200 万文件 · Top 150 检索（P95 设计目标）</span>
          </div>
          <h3>200 万文件毫秒直达，原生中文拼音</h3>
          <p>自研 NTFS 引擎直接读取 USN 日志，零托管引用的紧凑内存布局。全拼、首字母、多音字统统命中。</p>
          <ul class="py">
            <li><code>zsjl</code><span>→</span>张三简历.docx</li>
            <li><code>cqyh</code><span>→</span>重庆银行报表.xlsx</li>
            <li><code>dianying</code><span>→</span>电影</li>
          </ul>
        </article>

        <!-- 3. Quick Switch & 直接打字 -->
        <article class="sf-card cell qs">
          <div class="type-demo" aria-hidden="true">
            <div class="keys"><kbd>d</kbd><kbd>y</kbd></div>
            <div class="pop">
              <span class="pop-q">dy<i /></span>
              <span class="pop-r"><b>电影</b><em>D:\媒体</em></span>
              <span class="pop-r dim"><b>打印机驱动</b><em>D:\工具</em></span>
            </div>
          </div>
          <h3>无 DLL 注入的 Quick Switch</h3>
          <p>
            “打开 / 另存为”对话框旁自动贴靠侧边栏，一键跳转并保留原文件名；在资源管理器里直接打字，默认英文直输、内置拼音秒出，告别输入法抢焦点与首键被吞。
          </p>
          <a class="more" :href="withBase('/guide/quick-switch')">了解 Quick Switch →</a>
        </article>

        <!-- 4. 主题 + 扩展 -->
        <article class="sf-card cell wide ext">
          <div class="cell-copy">
            <h3>四套内置主题，JSONC 配置与前缀脚本插件</h3>
            <p>
              Win11 Mica、液态玻璃等主题原生调用 DWM 硬件毛玻璃并跟随系统深浅色。保留注释的 <code>settings.jsonc</code> 自带 Schema 补全；用 C# DLL 或几行 Python / PowerShell 就能写插件。
            </p>
            <div class="swatches">
              <span v-for="s in swatches" :key="s.id" class="sw" :style="s.vars" :title="s.label">
                <i class="sw-bar" /><i class="sw-line" /><i class="sw-line short" />
              </span>
            </div>
          </div>
          <div class="code" aria-label="脚本插件 plugin.json 示例">
            <div class="code-head"><span /><span /><span /><em>plugins/web-search/plugin.json</em></div>
<pre><code><span class="p">{</span>
  <span class="k">"id"</span>: <span class="s">"web-search"</span>,
  <span class="k">"name"</span>: <span class="s">"网页搜索"</span>,
  <span class="c">// 输入「ws 关键词」即触发</span>
  <span class="k">"trigger"</span>: <span class="s">"ws"</span>,
  <span class="k">"command"</span>: <span class="s">"py"</span>,
  <span class="k">"args"</span>: [<span class="s">"-3"</span>, <span class="s">"main.py"</span>]
<span class="p">}</span></code></pre>
          </div>
        </article>
      </div>
    </div>
  </section>
</template>

<style scoped>
.bento {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 16px;
  margin-top: 56px;
}

.cell {
  display: flex;
  flex-direction: column;
  gap: 14px;
  padding: 28px;
  overflow: hidden;
}

.cell.wide {
  grid-column: span 2;
}

.cell h3 {
  margin: 0;
  font-size: 20px;
  line-height: 1.35;
  font-weight: 650;
  letter-spacing: -0.01em;
  color: var(--vp-c-text-1);
  text-wrap: balance;
  word-break: keep-all;
  overflow-wrap: anywhere;
}

.cell p {
  margin: 0;
  font-size: 14.5px;
  line-height: 1.75;
  color: var(--vp-c-text-2);
}

.cell code {
  padding: 1px 6px;
  border-radius: 5px;
  background: var(--sf-muted-surface);
  font-size: 0.88em;
}

.more {
  margin-top: auto;
  font-size: 14px;
  font-weight: 600;
  color: var(--vp-c-brand-1);
  text-decoration: none;
}

/* 架构图 */
.arch-diagram {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(90px, 0.8fr) minmax(0, 1fr);
  align-items: center;
  gap: 10px;
  margin-top: 6px;
}

.node {
  display: flex;
  flex-direction: column;
  gap: 6px;
  min-width: 0;
  padding: 16px;
  border: 1px solid var(--sf-card-border-strong);
  border-radius: 14px;
  background: var(--vp-c-bg);
}

.node-name {
  font-family: var(--vp-font-family-mono);
  font-size: 13.5px;
  font-weight: 600;
  color: var(--vp-c-text-1);
}

.node-sub {
  margin-bottom: 4px;
  font-size: 12px;
  color: var(--vp-c-text-3);
}

.node-tag {
  width: fit-content;
  padding: 2px 8px;
  border-radius: 6px;
  background: var(--vp-c-brand-soft);
  color: var(--vp-c-brand-1);
  font-size: 11.5px;
  font-weight: 500;
}

.pipe {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 8px;
  min-width: 0;
}

.pipe-label {
  font-size: 11px;
  color: var(--vp-c-text-3);
  text-align: center;
  line-height: 1.4;
}

.pipe-line {
  position: relative;
  width: 100%;
  height: 2px;
  border-radius: 2px;
  background: linear-gradient(90deg, transparent, var(--vp-c-brand-1), transparent);
  opacity: 0.8;
}

.pipe-line i {
  position: absolute;
  top: -3px;
  left: 0;
  width: 8px;
  height: 8px;
  border-radius: 50%;
  background: var(--vp-c-brand-1);
  box-shadow: 0 0 12px var(--vp-c-brand-1);
  animation: packet 2.4s cubic-bezier(0.65, 0, 0.35, 1) infinite alternate;
}

@keyframes packet {
  from {
    left: 0;
  }
  to {
    left: calc(100% - 8px);
  }
}

.timeouts {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 8px;
  margin: 4px 0 0;
  padding: 0;
  list-style: none;
}

.timeouts li {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin: 0;
  padding: 10px 12px;
  border: 1px dashed var(--sf-card-border-strong);
  border-radius: 10px;
}

.timeouts span {
  font-size: 11.5px;
  color: var(--vp-c-text-3);
}

.timeouts b {
  font-family: var(--vp-font-family-mono);
  font-size: 15px;
  color: var(--vp-c-text-1);
}

/* 速度 */
.stat {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding-bottom: 14px;
  border-bottom: 1px solid var(--sf-hairline);
}

.stat-num {
  font-size: 52px;
  font-weight: 750;
  line-height: 1;
  letter-spacing: -0.04em;
  color: var(--vp-c-text-1);
}

.stat-num small {
  margin-left: 4px;
  font-size: 22px;
  font-weight: 600;
  letter-spacing: 0;
  color: var(--vp-c-brand-1);
}

.stat-label {
  font-size: 12.5px;
  color: var(--vp-c-text-3);
}

.py {
  display: flex;
  flex-direction: column;
  gap: 8px;
  margin: auto 0 0;
  padding: 0;
  list-style: none;
}

.py li {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0;
  font-size: 13.5px;
  color: var(--vp-c-text-1);
}

.py li span {
  color: var(--vp-c-text-3);
}

.py code {
  min-width: 78px;
  color: var(--vp-c-brand-1);
  text-align: center;
}

/* 直接打字 */
.type-demo {
  display: flex;
  align-items: center;
  gap: 14px;
  min-height: 112px;
  padding: 16px;
  border-radius: 14px;
  background: var(--sf-muted-surface);
}

.keys {
  display: flex;
  gap: 6px;
}

.keys kbd {
  display: grid;
  place-items: center;
  width: 34px;
  height: 34px;
  border: 1px solid var(--sf-card-border-strong);
  border-bottom-width: 3px;
  border-radius: 8px;
  background: var(--vp-c-bg);
  font-family: var(--vp-font-family-mono);
  font-size: 15px;
  font-weight: 600;
  color: var(--vp-c-text-1);
}

.pop {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
  flex: 1;
  padding: 8px;
  border: 1px solid var(--sf-card-border-strong);
  border-radius: 10px;
  background: var(--vp-c-bg);
  box-shadow: 0 10px 24px -14px rgba(2, 8, 23, 0.4);
}

.pop-q {
  display: flex;
  align-items: center;
  padding: 2px 6px 6px;
  border-bottom: 1px solid var(--sf-hairline);
  font-size: 13px;
  color: var(--vp-c-text-1);
}

.pop-q i {
  width: 1.5px;
  height: 14px;
  margin-left: 1px;
  background: var(--vp-c-brand-1);
  animation: blink 1s steps(1) infinite;
}

.pop-r {
  display: flex;
  align-items: baseline;
  gap: 8px;
  min-width: 0;
  padding: 4px 6px;
  border-radius: 6px;
  background: var(--vp-c-brand-soft);
  font-size: 12.5px;
  white-space: nowrap;
}

.pop-r.dim {
  background: transparent;
}

.pop-r b {
  color: var(--vp-c-text-1);
  font-weight: 600;
}

.pop-r em {
  overflow: hidden;
  font-style: normal;
  font-size: 11px;
  color: var(--vp-c-text-3);
  text-overflow: ellipsis;
}

@keyframes blink {
  50% {
    opacity: 0;
  }
}

/* 主题 + 扩展 */
.ext {
  flex-direction: row;
  gap: 24px;
}

.ext .cell-copy {
  display: flex;
  flex-direction: column;
  gap: 14px;
  min-width: 0;
  flex: 1;
}

.swatches {
  display: flex;
  gap: 10px;
  margin-top: auto;
}

.sw {
  position: relative;
  display: flex;
  flex-direction: column;
  gap: 5px;
  width: 64px;
  height: 46px;
  padding: 8px;
  border-radius: var(--lw-radius);
  background: var(--lw-bg);
  box-shadow: 0 0 0 1px var(--lw-edge-b), 0 8px 16px -10px rgba(2, 8, 23, 0.5);
}

.sw-bar {
  width: 100%;
  height: 8px;
  border-radius: 3px;
  background: var(--lw-selected);
  box-shadow: inset 2px 0 0 var(--lw-accent);
}

.sw-line {
  width: 80%;
  height: 4px;
  border-radius: 2px;
  background: var(--lw-text-3);
  opacity: 0.6;
}

.sw-line.short {
  width: 50%;
}

.code {
  flex: none;
  width: min(380px, 48%);
  overflow: hidden;
  border: 1px solid var(--sf-card-border-strong);
  border-radius: 14px;
  background: #0f1420;
  color: #d6deeb;
}

.code-head {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 10px 12px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.06);
}

.code-head span {
  width: 9px;
  height: 9px;
  border-radius: 50%;
  background: rgba(255, 255, 255, 0.14);
}

.code-head em {
  margin-left: 6px;
  overflow: hidden;
  font-style: normal;
  font-size: 11px;
  color: rgba(214, 222, 235, 0.55);
  white-space: nowrap;
  text-overflow: ellipsis;
}

.code pre {
  margin: 0;
  padding: 14px 16px 16px;
  overflow-x: auto;
  font-family: var(--vp-font-family-mono);
  font-size: 12.5px;
  line-height: 1.75;
}

.code code {
  padding: 0;
  background: none;
  font-size: inherit;
}

.code .k {
  color: #7fdbca;
}

.code .s {
  color: #ecc48d;
}

.code .c {
  color: #637777;
  font-style: italic;
}

.code .p {
  color: #c792ea;
}

@media (max-width: 960px) {
  .bento {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .cell.wide {
    grid-column: span 2;
  }

  .timeouts {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (max-width: 680px) {
  .bento {
    grid-template-columns: minmax(0, 1fr);
    margin-top: 40px;
  }

  .cell.wide {
    grid-column: auto;
  }

  .cell {
    padding: 22px;
  }

  .arch-diagram {
    grid-template-columns: minmax(0, 1fr);
  }

  .pipe-line {
    width: 2px;
    height: 36px;
    background: linear-gradient(180deg, transparent, var(--vp-c-brand-1), transparent);
  }

  .pipe-line i {
    top: 0;
    left: -3px;
    animation-name: packet-v;
  }

  .ext {
    flex-direction: column;
  }

  .code {
    width: 100%;
  }
}

@keyframes packet-v {
  from {
    top: 0;
  }
  to {
    top: calc(100% - 8px);
  }
}
</style>
