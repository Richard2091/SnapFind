# SnapFind 官网与文档站设计规格书（VitePress）

> 目标：在主仓库 `website/` 目录下构建「高颜值产品官网 + 在线文档站」一体化站点，托管于 GitHub Pages（支持后续绑定自定义域名）。
> 视觉方向：现代、高级、克制、精致（对标 Raycast / Linear / VitePress 现代桌面工具风格），避免廉价渐变堆砌与模板感。

## 1. 技术选型与目录结构

- **框架**：VitePress 1.x（Vue 3 + Vite），支持自定义首页 Vue 组件与本地中文全文检索（`provider: 'local'`）。
- **目录规划**：
```text
website/
├── package.json
├── .vitepress/
│   ├── config.mts           # 导航、侧边栏、中文检索、SEO 与 base 路径
│   └── theme/
│       ├── index.ts         # 扩展默认主题，注册首页自定义组件
│       ├── custom.css       # 品牌色彩变量、字号排版、玻璃卡片与微动效变量
│       └── components/      # 首页精雕交互演示组件（如主题切换预览、对比模块）
├── public/                  # Logo、OG 社交分享图、演示动图/视频（WebP/MP4）
├── index.md                 # 官网首页（layout: home 或自定义 Landing 组件）
└── guide/                   # 面向终端用户与插件作者的在线文档
    ├── getting-started.md   # 安装版/便携版下载、首扫说明、核心快捷键
    ├── quick-switch.md      # 对话框右侧边栏、Ctrl+G、资源管理器直接打字与双击菜单
    ├── search-syntax.md     # 中文全拼/首字母、路径片段、扩展名过滤、排序规则
    ├── config.md            # settings.jsonc 配置说明与 Schema 自动补全
    ├── themes.md            # 四套内置主题 + theme.json 定制（及 v1.1 XAML 扩展）
    └── plugins.md           # SnapFind.PluginSdk (C#) 与前缀脚本插件开发指南
```

## 2. 官网首页信息架构（Landing Page）

1. **顶部导航（Navbar）**：Logo + `首页` / `文档` / `更新日志` / `GitHub` + 深浅色切换 + 醒目 `下载` 入口。
2. **Hero 首屏**：
   - 一句直击痛点的定位文案（免费开源、双进程不卡死、毫秒搜全盘、替代 Listary）。
   - 双按钮：主按钮 `下载 Windows 版`（直链 GitHub Releases 最新安装版/便携版）+ 次按钮 `阅读文档`。
   - **视觉焦点**：高质量真实产品录屏/动图或精雕交互演示（展示呼出搜索、中文拼音秒出、以及右侧贴靠 Quick Switch 侧边栏）。
3. **核心卖点展示区（Bento Grid / 交替图文）**：
   - 双进程防假死架构（零阻塞、不拖死资源管理器）
   - 200 万文件毫秒直达 + 原生中文拼音
   - 无 DLL 注入 Quick Switch & 英文直输内置拼音秒出（告别 IME 抢焦点）
   - 4 套内置主题（重点呈现 Win11 与液态玻璃）+ JSONC / 前缀脚本插件
4. **核心对比表（SnapFind vs Listary）**：聚焦开源免费、防假死、中文输入法体验、无 DLL 注入、主题与脚本扩展。
5. **底部行动号召（CTA）与简洁页脚**：引导下载、Star 仓库与进入文档。

## 3. 文档站体验要求

- **开箱即用中文搜索**：启用 VitePress 内置 `local` 模糊搜索并汉化界面文案。
- **双人群渐进式导航**：侧边栏清晰区分「快速上手（普通用户）」与「极客与扩展（配置/主题/插件）」。
- **代码体验**：所有 `settings.jsonc`、`theme.json`、Python/C# 示例支持语法高亮与一键复制。
- **响应式与深浅色**：桌面端三栏布局（左导航 / 中正文 / 右大纲），移动端自动折叠侧边栏；跟随系统深浅色并支持手动切换。

## 4. 自动部署（GitHub Pages）

- 新增 `.github/workflows/deploy-docs.yml`：仅当 `website/**` 或 workflow 自身变更并推送到 `main` 时触发构建。
- 使用官方 `actions/upload-pages-artifact` + `actions/deploy-pages` 自动发布至 GitHub Pages（无需手动维护 `gh-pages` 分支）。
- `config.mts` 中默认配置 `base: '/snapfind/'`；绑定独立域名时切换为 `base: '/'` 并在 `website/public/` 放入 `CNAME`。

## 5. 验收标准

1. `npm run docs:build` 零报错、零死链通过构建。
2. 首页在 1440px 桌面端与 390px 移动端均排版精致、无溢出或文字错行，深浅色模式下对比度均清晰舒适。
3. 文档站本地中文搜索能准确检索“快捷键”“液态玻璃”“脚本插件”等关键词。
4. 推送至 GitHub `main` 分支后，GitHub Actions 自动部署成功且静态资源路径加载正常。
