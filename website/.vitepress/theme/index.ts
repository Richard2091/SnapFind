import { h } from 'vue'
import type { Theme } from 'vitepress'
import DefaultTheme from 'vitepress/theme'
import NavDownload from './components/NavDownload.vue'
import HomeHero from './components/HomeHero.vue'
import FeatureBento from './components/FeatureBento.vue'
import ThemeShowcase from './components/ThemeShowcase.vue'
import CompareTable from './components/CompareTable.vue'
import HomeCta from './components/HomeCta.vue'
import './custom.css'

export default {
  extends: DefaultTheme,
  Layout() {
    return h(DefaultTheme.Layout, null, {
      // 导航栏右侧常驻醒目的「下载」入口（桌面端）
      'nav-bar-content-after': () => h(NavDownload),
      // 移动端展开菜单底部
      'nav-screen-content-after': () => h(NavDownload, { screen: true })
    })
  },
  enhanceApp({ app }) {
    app.component('HomeHero', HomeHero)
    app.component('FeatureBento', FeatureBento)
    app.component('ThemeShowcase', ThemeShowcase)
    app.component('CompareTable', CompareTable)
    app.component('HomeCta', HomeCta)
  }
} satisfies Theme
