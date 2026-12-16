import { defineConfigWithTheme, type DefaultTheme } from 'vitepress'

/**
 * GitHub 仓库（owner/name）。在 GitHub Actions 中自动读取 GITHUB_REPOSITORY；
 * 本地构建时可用环境变量 SNAPFIND_REPO 覆盖，未配置时仅链接站内安装说明。
 */
const repoSlug = [process.env.SNAPFIND_REPO, process.env.GITHUB_REPOSITORY]
  .map(value => value?.trim())
  .find(value => value && /^[\w-]+\/(?!\.{1,2}$)[\w.-]+$/.test(value)) || ''
const [repoOwner, repoName] = repoSlug.split('/')
const repoUrl = repoSlug ? `https://github.com/${repoSlug}` : ''

/**
 * 项目站路径保留仓库名的大小写，本地未配置仓库时使用 /snapfind/。
 * 绑定独立域名时改为 base: '/'，并在 website/public/ 中放入 CNAME 文件。
 */
const base = repoName ? `/${repoName}/` : '/snapfind/'
const siteUrl = repoUrl ? `https://${repoOwner.toLowerCase()}.github.io${base}` : base

const title = 'SnapFind'
const tagline = '免费的 Windows 文件搜索与应用启动器'
const description =
  '使用 SnapFind 按文件名、拼音或首字母搜索文件和应用，在结果旁预览图片、文本和视频缩略图，或从文件对话框跳转到常用目录。'

export interface SnapFindThemeConfig extends DefaultTheme.Config {
  /** GitHub 仓库地址 */
  repo: string
  /** 最新发行版下载页 */
  releases: string
}

export default defineConfigWithTheme<SnapFindThemeConfig>({
  lang: 'zh-CN',
  title,
  titleTemplate: `:title · ${title}`,
  description,
  base,
  cleanUrls: true,
  lastUpdated: true,
  sitemap: repoUrl ? { hostname: siteUrl } : undefined,

  head: [
    ['link', { rel: 'icon', type: 'image/svg+xml', href: `${base}logo.svg` }],
    ['meta', { name: 'theme-color', content: '#0067c0' }],
    ['meta', { name: 'keywords', content: 'SnapFind, Listary 替代, Windows 启动器, 文件搜索, 拼音搜索, Quick Switch, Everything, 效率工具' }],
    ['meta', { property: 'og:type', content: 'website' }],
    ['meta', { property: 'og:locale', content: 'zh_CN' }],
    ['meta', { property: 'og:site_name', content: title }],
    ['meta', { property: 'og:title', content: `${title} · ${tagline}` }],
    ['meta', { property: 'og:description', content: description }],
    ['meta', { property: 'og:url', content: siteUrl }],
    ['meta', { property: 'og:image', content: `${siteUrl}share-icon.png` }],
    ['meta', { property: 'og:image:width', content: '192' }],
    ['meta', { property: 'og:image:height', content: '192' }],
    ['meta', { name: 'twitter:card', content: 'summary' }],
    ['meta', { name: 'twitter:image', content: `${siteUrl}share-icon.png` }]
  ],

  markdown: {
    theme: { light: 'github-light', dark: 'github-dark' },
    container: {
      tipLabel: '提示',
      warningLabel: '注意',
      dangerLabel: '警告',
      infoLabel: '说明',
      detailsLabel: '详细信息'
    }
  },

  themeConfig: {
    repo: repoUrl,
    releases: repoUrl ? `${repoUrl}/releases` : `${base}guide/getting-started`,

    logo: { light: '/logo-light.svg', dark: '/logo-dark.svg', alt: 'SnapFind' },
    siteTitle: 'SnapFind',

    nav: [
      { text: '首页', link: '/' },
      { text: '文档', link: '/guide/getting-started', activeMatch: '^/guide/' },
      { text: '更新日志', link: '/changelog' },
      ...(repoUrl ? [
        { text: '许可说明', link: `${repoUrl}/blob/main/LICENSING.md` },
        { text: '源码仓库', link: repoUrl }
      ] : [])
    ],

    sidebar: {
      '/guide/': [
        {
          text: '快速上手',
          items: [
            { text: '安装与首次使用', link: '/guide/getting-started' },
            { text: '文件对话框与资源管理器', link: '/guide/quick-switch' },
            { text: '搜索、预览与常用工具', link: '/guide/search-syntax' }
          ]
        },
        {
          text: '极客与扩展',
          items: [
            { text: '配置文件', link: '/guide/config' },
            { text: '主题与外观', link: '/guide/themes' },
            { text: '插件开发', link: '/guide/plugins' }
          ]
        }
      ]
    },

    socialLinks: repoUrl ? [{ icon: 'github', link: repoUrl, ariaLabel: '源码仓库' }] : [],

    footer: {
      //   让分隔点跟随前文，窄屏换行时不会出现在行首
      message: '免费的 Windows 文件搜索与应用启动器 · 文档由 VitePress 驱动',
      copyright: `Copyright © ${new Date().getFullYear()} SnapFind · <a href="${base}third-party-notices.txt">第三方声明</a>`
    },

    outline: { level: [2, 3], label: '本页目录' },
    docFooter: { prev: '上一篇', next: '下一篇' },
    lastUpdated: {
      text: '最后更新',
      formatOptions: { dateStyle: 'medium', timeStyle: 'short' }
    },
    editLink: repoUrl ? {
      pattern: `${repoUrl}/edit/main/website/:path`,
      text: '编辑此页'
    } : undefined,
    notFound: {
      title: '页面不存在',
      quote: '你要找的页面可能已被移动或删除。试试顶部搜索，或回到首页。',
      linkLabel: '返回首页',
      linkText: '返回首页'
    },

    darkModeSwitchLabel: '外观',
    lightModeSwitchTitle: '切换到浅色模式',
    darkModeSwitchTitle: '切换到深色模式',
    sidebarMenuLabel: '文档目录',
    returnToTopLabel: '回到顶部',
    langMenuLabel: '切换语言',
    externalLinkIcon: true,

    search: {
      provider: 'local',
      options: {
        // 中文按词切分：MiniSearch 默认只按空格/标点分词，整句中文会变成一个超长 token，
        // 导致“快捷键”“液态玻璃”这类词搜不到。这里用 Intl.Segmenter 做中英文混合分词。
        // 注意：该函数会被序列化到浏览器端执行，必须自包含（不能引用外部变量）。
        miniSearch: {
          options: {
            tokenize: (text: string) => {
              const g = globalThis as unknown as { __sfSegmenter?: { segment(input: string): Iterable<{ segment: string; isWordLike?: boolean }> } }
              const Segmenter = (Intl as unknown as { Segmenter?: new (locale: string, options: { granularity: string }) => { segment(input: string): Iterable<{ segment: string; isWordLike?: boolean }> } }).Segmenter
              if (!Segmenter) {
                return text.split(/[\s\p{P}\p{S}]+/u).filter(Boolean)
              }
              g.__sfSegmenter ??= new Segmenter('zh-CN', { granularity: 'word' })
              const tokens: string[] = []
              for (const part of g.__sfSegmenter.segment(text)) {
                if (part.isWordLike) tokens.push(part.segment)
              }
              return tokens
            }
          },
          searchOptions: {
            combineWith: 'AND',
            fuzzy: 0.2,
            prefix: true,
            boost: { title: 4, text: 2, titles: 1 }
          }
        },
        translations: {
          button: {
            buttonText: '搜索文档',
            buttonAriaLabel: '搜索文档'
          },
          modal: {
            displayDetails: '显示详细列表',
            resetButtonTitle: '清除查询',
            backButtonTitle: '关闭搜索',
            noResultsText: '没有找到相关结果',
            footer: {
              selectText: '选择',
              selectKeyAriaLabel: '回车',
              navigateText: '切换',
              navigateUpKeyAriaLabel: '上方向键',
              navigateDownKeyAriaLabel: '下方向键',
              closeText: '关闭',
              closeKeyAriaLabel: '退出键'
            }
          }
        }
      }
    }
  }
})
