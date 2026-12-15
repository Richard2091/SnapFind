<script setup lang="ts">
import { withBase } from 'vitepress'

interface Row {
  topic: string
  sf: string
  sfNote?: string
  other: string
  otherNote?: string
  /** 'yes' 明确优势；'partial' 部分支持 / 有条件 */
  sfLevel: 'yes' | 'partial'
  otherLevel: 'yes' | 'partial' | 'no' | 'unknown'
}

const rows: Row[] = [
  {
    topic: '开源与价格',
    sf: '开源，全部功能免费',
    sfNote: '源码托管于 GitHub，无功能分级',
    sfLevel: 'yes',
    other: '闭源，高级功能需付费',
    otherNote: '基础版免费，Pro 版买断',
    otherLevel: 'partial'
  },
  {
    topic: '防假死设计',
    sf: '双进程隔离 + 硬超时熔断',
    sfNote: '索引在独立服务进程，IPC / UIA / 插件均有超时',
    sfLevel: 'yes',
    other: '架构未公开',
    otherNote: '社区有资源管理器卡顿、假死的反馈',
    otherLevel: 'unknown'
  },
  {
    topic: '中文输入法体验',
    sf: '英文直输，内置拼音秒出',
    sfNote: '全拼 / 首字母 / 多音字，无需切换输入法',
    sfLevel: 'yes',
    other: '支持拼音搜索',
    otherNote: '直接打字时与输入法的配合因版本而异',
    otherLevel: 'partial'
  },
  {
    topic: '对话框集成方式',
    sf: '无 DLL 注入',
    sfNote: '基于 UI Automation 与窗口消息，独立侧边栏贴靠',
    sfLevel: 'yes',
    other: '实现细节未公开',
    otherNote: '在对话框内嵌入式工具条',
    otherLevel: 'unknown'
  },
  {
    topic: '主题与外观',
    sf: '4 套内置主题 · Mica / Acrylic',
    sfNote: '跟随系统深浅色；theme.json 自定义开发中',
    sfLevel: 'yes',
    other: '少量外观选项',
    otherLevel: 'partial'
  },
  {
    topic: '配置与扩展',
    sf: 'settings.jsonc + 脚本插件',
    sfNote: '保留注释、Schema 补全；C# DLL 或任意语言脚本',
    sfLevel: 'yes',
    other: '图形界面设置，自定义关键字',
    otherNote: '无公开的插件 API',
    otherLevel: 'partial'
  }
]

const levelLabel: Record<string, string> = { yes: '支持', partial: '部分', no: '不支持', unknown: '未公开' }
</script>

<template>
  <section class="sf-section" id="compare">
    <div class="sf-container narrow">
      <div class="sf-head-center">
        <span class="sf-eyebrow">对比</span>
        <h2 class="sf-section-title">SnapFind 与 Listary</h2>
        <p class="sf-section-lead">同样是“打字即达”，SnapFind 把稳定性、中文体验和可扩展性放在第一位。</p>
      </div>

      <div class="table sf-card" role="table" aria-label="SnapFind 与 Listary 功能对比">
        <div class="tr head" role="row">
          <span role="columnheader" class="th topic">对比项</span>
          <span role="columnheader" class="th sf">
            <img class="sf-logo-light" :src="withBase('/logo-light.svg')" alt="" width="20" height="20" />
            <img class="sf-logo-dark" :src="withBase('/logo-dark.svg')" alt="" width="20" height="20" />SnapFind
          </span>
          <span role="columnheader" class="th other">Listary</span>
        </div>
        <div v-for="r in rows" :key="r.topic" class="tr" role="row">
          <span role="rowheader" class="td topic">{{ r.topic }}</span>
          <span role="cell" class="td sf">
            <span class="mark" :class="r.sfLevel" :aria-label="levelLabel[r.sfLevel]">
              <svg v-if="r.sfLevel === 'yes'" viewBox="0 0 16 16"><path d="m3.5 8.5 3 3 6-7" /></svg>
              <svg v-else viewBox="0 0 16 16"><path d="M4 8h8" /></svg>
            </span>
            <span class="val">
              <b>{{ r.sf }}</b>
              <small v-if="r.sfNote">{{ r.sfNote }}</small>
            </span>
          </span>
          <span role="cell" class="td other">
            <span class="mark" :class="r.otherLevel" :aria-label="levelLabel[r.otherLevel]">
              <svg v-if="r.otherLevel === 'yes'" viewBox="0 0 16 16"><path d="m3.5 8.5 3 3 6-7" /></svg>
              <svg v-else-if="r.otherLevel === 'no'" viewBox="0 0 16 16"><path d="m4.5 4.5 7 7m0-7-7 7" /></svg>
              <svg v-else-if="r.otherLevel === 'unknown'" viewBox="0 0 16 16"><path d="M8 11.6v.1M6.2 6.2a1.9 1.9 0 1 1 2.6 1.8c-.5.2-.8.6-.8 1.1v.4" /></svg>
              <svg v-else viewBox="0 0 16 16"><path d="M4 8h8" /></svg>
            </span>
            <span class="val">
              <b>{{ r.other }}</b>
              <small v-if="r.otherNote">{{ r.otherNote }}</small>
            </span>
          </span>
        </div>
      </div>
      <p class="foot">
        注：Listary 一列依据其官网公开信息与社区用户反馈整理（截至 2026 年 12 月），不同版本可能存在差异；Listary 为其所有者的商标。
      </p>
    </div>
  </section>
</template>

<style scoped>
.narrow {
  max-width: 960px;
}

.table {
  margin-top: 56px;
  overflow: hidden;
  padding: 0;
}

.tr {
  display: grid;
  grid-template-columns: 180px minmax(0, 1.15fr) minmax(0, 1fr);
  border-top: 1px solid var(--sf-hairline);
}

.tr.head {
  border-top: 0;
  background: var(--sf-muted-surface);
}

.th,
.td {
  display: flex;
  align-items: flex-start;
  gap: 12px;
  min-width: 0;
  padding: 18px 22px;
}

.th {
  align-items: center;
  padding-top: 14px;
  padding-bottom: 14px;
  font-size: 13px;
  font-weight: 650;
  color: var(--vp-c-text-2);
}

.th.sf {
  gap: 8px;
  color: var(--vp-c-text-1);
}

.td.topic {
  font-size: 14px;
  font-weight: 600;
  color: var(--vp-c-text-1);
}

.td.sf,
.th.sf {
  background: color-mix(in srgb, var(--vp-c-brand-1) 5%, transparent);
}

.mark {
  display: grid;
  place-items: center;
  flex: none;
  width: 22px;
  height: 22px;
  margin-top: 1px;
  border-radius: 50%;
}

.mark svg {
  width: 14px;
  height: 14px;
  fill: none;
  stroke: currentColor;
  stroke-width: 1.8;
  stroke-linecap: round;
  stroke-linejoin: round;
}

.mark.yes {
  background: var(--vp-c-brand-soft);
  color: var(--vp-c-brand-1);
}

.mark.partial,
.mark.unknown {
  background: var(--sf-muted-surface);
  color: var(--vp-c-text-3);
  box-shadow: inset 0 0 0 1px var(--sf-card-border-strong);
}

.mark.no {
  background: var(--vp-c-danger-soft);
  color: var(--vp-c-danger-1);
}

.val {
  display: flex;
  flex-direction: column;
  gap: 3px;
  min-width: 0;
}

.val b {
  /* 标题短语只在标点与空格处换行，窄屏下也不会把“免费”“熔断”拆开 */
  word-break: keep-all;
  overflow-wrap: anywhere;
  font-size: 14.5px;
  font-weight: 600;
  line-height: 1.5;
  color: var(--vp-c-text-1);
}

.td.other .val b {
  font-weight: 500;
  color: var(--vp-c-text-2);
}

.val small {
  font-size: 12.5px;
  line-height: 1.6;
  color: var(--vp-c-text-3);
}

.foot {
  margin: 14px 4px 0;
  font-size: 12px;
  line-height: 1.7;
  color: var(--vp-c-text-3);
}

@media (max-width: 720px) {
  .table {
    margin-top: 40px;
  }

  .tr {
    grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
  }

  .tr.head .topic {
    display: none;
  }

  .td.topic {
    grid-column: 1 / -1;
    padding: 14px 16px 0;
    background: none;
    font-size: 13px;
    color: var(--vp-c-text-2);
  }

  .th,
  .td {
    gap: 8px;
    padding: 10px 16px 16px;
  }

  .th {
    padding: 12px 16px;
  }

  .td.sf {
    background: none;
  }

  .mark {
    width: 18px;
    height: 18px;
  }

  .mark svg {
    width: 12px;
    height: 12px;
  }

  .val b {
    font-size: 13.5px;
  }

  .val small {
    font-size: 12px;
  }
}
</style>
