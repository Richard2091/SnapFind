// 由 src/SnapFind.Core/Themes/ThemeDefinitions.cs 中的内置主题调色板转换而来（WPF #AARRGGBB 原值）。
// 修改产品主题色后，请同步更新此文件，确保官网预览与真实产品一致。

export interface ThemePalette {
  WindowBg: string
  BorderTopLeft: string
  BorderMid: string
  BorderBottomRight: string
  TextPrimary: string
  TextSecondary: string
  TextMuted: string
  Accent: string
  AccentSoftBg: string
  AccentBorder: string
  HoverBg: string
  SelectedBg: string
  InputBg: string
  InputBorder: string
  BadgeBg: string
  BadgeBorder: string
  FooterBg: string
  Divider: string
  IconFallback: string
  backdrop: 'Acrylic' | 'Mica'
}

export interface ProductTheme {
  id: string
  label: string
  tag: string
  description: string
  /** 预览用窗口圆角（px），近似对应各主题在 DWM 下的视觉效果 */
  radius: number
  light: ThemePalette
  dark: ThemePalette
}

export const productThemes: ProductTheme[] = [
  {
    id: 'obsidian-fluent',
    label: 'Obsidian Fluent',
    tag: '默认',
    description: 'SnapFind 默认主题：沉稳的曜石底色与 Fluent 蓝强调色，Acrylic 毛玻璃材质。',
    radius: 10,
    light: {
      WindowBg: '#FBFFFFFF',
      BorderTopLeft: '#FFFFFFFF',
      BorderMid: '#2A64748B',
      BorderBottomRight: '#4264748B',
      TextPrimary: '#0F172A',
      TextSecondary: '#475569',
      TextMuted: '#64748B',
      Accent: '#0067C0',
      AccentSoftBg: '#180067C0',
      AccentBorder: '#4D0067C0',
      HoverBg: '#0D0F172A',
      SelectedBg: '#1E0067C0',
      InputBg: '#080F172A',
      InputBorder: '#1C0F172A',
      BadgeBg: '#140067C0',
      BadgeBorder: '#2E0067C0',
      FooterBg: '#070F172A',
      Divider: '#140F172A',
      IconFallback: '#2563EB',
      backdrop: 'Acrylic'
    },
    dark: {
      WindowBg: '#F5141822',
      BorderTopLeft: '#48FFFFFF',
      BorderMid: '#1EFFFFFF',
      BorderBottomRight: '#26FFFFFF',
      TextPrimary: '#F8FAFC',
      TextSecondary: '#94A3B8',
      TextMuted: '#64748B',
      Accent: '#60CDFF',
      AccentSoftBg: '#1E60CDFF',
      AccentBorder: '#4860CDFF',
      HoverBg: '#12FFFFFF',
      SelectedBg: '#2860CDFF',
      InputBg: '#0EFFFFFF',
      InputBorder: '#1EFFFFFF',
      BadgeBg: '#1860CDFF',
      BadgeBorder: '#3460CDFF',
      FooterBg: '#0A000000',
      Divider: '#18FFFFFF',
      IconFallback: '#7AA2D6',
      backdrop: 'Acrylic'
    }
  },
  {
    id: 'win11-mica',
    label: 'Win11 Mica',
    tag: 'Win11 推荐',
    description: '原生 Fluent 2 美学与 Mica 柔和底色，系统 8px 圆角，安静克制。',
    radius: 8,
    light: {
      WindowBg: '#FBF5F6FA',
      BorderTopLeft: '#E6FFFFFF',
      BorderMid: '#2A64748B',
      BorderBottomRight: '#4064748B',
      TextPrimary: '#111827',
      TextSecondary: '#4B5563',
      TextMuted: '#6B7280',
      Accent: '#4F46E5',
      AccentSoftBg: '#1A4F46E5',
      AccentBorder: '#4D4F46E5',
      HoverBg: '#0D111827',
      SelectedBg: '#1D4F46E5',
      InputBg: '#08111827',
      InputBorder: '#1C111827',
      BadgeBg: '#144F46E5',
      BadgeBorder: '#2E4F46E5',
      FooterBg: '#07111827',
      Divider: '#14111827',
      IconFallback: '#4F46E5',
      backdrop: 'Mica'
    },
    dark: {
      WindowBg: '#F71B1E28',
      BorderTopLeft: '#42FFFFFF',
      BorderMid: '#1CFFFFFF',
      BorderBottomRight: '#26FFFFFF',
      TextPrimary: '#F3F4F6',
      TextSecondary: '#9CA3AF',
      TextMuted: '#6B7280',
      Accent: '#818CF8',
      AccentSoftBg: '#20818CF8',
      AccentBorder: '#48818CF8',
      HoverBg: '#12FFFFFF',
      SelectedBg: '#24818CF8',
      InputBg: '#0EFFFFFF',
      InputBorder: '#1EFFFFFF',
      BadgeBg: '#1A818CF8',
      BadgeBorder: '#36818CF8',
      FooterBg: '#0A000000',
      Divider: '#18FFFFFF',
      IconFallback: '#818CF8',
      backdrop: 'Mica'
    }
  },
  {
    id: 'win10-classic',
    label: 'Win10 Acrylic',
    tag: '经典',
    description: '经典 Win10 Acrylic 磨砂、小圆角与利落边框，熟悉又高效。',
    radius: 4,
    light: {
      WindowBg: '#F7F3F5F9',
      BorderTopLeft: '#E6FFFFFF',
      BorderMid: '#2E64748B',
      BorderBottomRight: '#45475569',
      TextPrimary: '#1A202C',
      TextSecondary: '#4A5568',
      TextMuted: '#718096',
      Accent: '#0078D4',
      AccentSoftBg: '#1A0078D4',
      AccentBorder: '#4D0078D4',
      HoverBg: '#0F1A202C',
      SelectedBg: '#200078D4',
      InputBg: '#081A202C',
      InputBorder: '#1E1A202C',
      BadgeBg: '#140078D4',
      BadgeBorder: '#2E0078D4',
      FooterBg: '#081A202C',
      Divider: '#141A202C',
      IconFallback: '#0078D4',
      backdrop: 'Acrylic'
    },
    dark: {
      WindowBg: '#F2151921',
      BorderTopLeft: '#40FFFFFF',
      BorderMid: '#1BFFFFFF',
      BorderBottomRight: '#26FFFFFF',
      TextPrimary: '#F7FAFC',
      TextSecondary: '#A0AEC0',
      TextMuted: '#718096',
      Accent: '#38BDF8',
      AccentSoftBg: '#1E38BDF8',
      AccentBorder: '#4438BDF8',
      HoverBg: '#12FFFFFF',
      SelectedBg: '#2438BDF8',
      InputBg: '#0EFFFFFF',
      InputBorder: '#1EFFFFFF',
      BadgeBg: '#1838BDF8',
      BadgeBorder: '#3438BDF8',
      FooterBg: '#0A000000',
      Divider: '#18FFFFFF',
      IconFallback: '#63B3ED',
      backdrop: 'Acrylic'
    }
  },
  {
    id: 'liquid-glass',
    label: 'Liquid Glass',
    tag: '液态玻璃',
    description: 'DWM 硬件毛玻璃底座叠加对角折光亮边与顶部内高光，通透而有层次。',
    radius: 12,
    light: {
      WindowBg: '#EEF0F8FF',
      BorderTopLeft: '#FFFFFFFF',
      BorderMid: '#587DD3FC',
      BorderBottomRight: '#6638BDF8',
      TextPrimary: '#0C192C',
      TextSecondary: '#3E546D',
      TextMuted: '#64748B',
      Accent: '#0284C7',
      AccentSoftBg: '#1C0284C7',
      AccentBorder: '#4D0284C7',
      HoverBg: '#100C192C',
      SelectedBg: '#220284C7',
      InputBg: '#0A0C192C',
      InputBorder: '#240284C7',
      BadgeBg: '#160284C7',
      BadgeBorder: '#360284C7',
      FooterBg: '#080C192C',
      Divider: '#180C192C',
      IconFallback: '#0EA5E9',
      backdrop: 'Acrylic'
    },
    dark: {
      WindowBg: '#E60F172A',
      BorderTopLeft: '#64FFFFFF',
      BorderMid: '#3838BDF8',
      BorderBottomRight: '#407DD3FC',
      TextPrimary: '#F0F9FF',
      TextSecondary: '#94A3B8',
      TextMuted: '#64748B',
      Accent: '#38BDF8',
      AccentSoftBg: '#2038BDF8',
      AccentBorder: '#4A38BDF8',
      HoverBg: '#14FFFFFF',
      SelectedBg: '#2838BDF8',
      InputBg: '#10FFFFFF',
      InputBorder: '#2C38BDF8',
      BadgeBg: '#1C38BDF8',
      BadgeBorder: '#3C38BDF8',
      FooterBg: '#0C000000',
      Divider: '#1AFFFFFF',
      IconFallback: '#38BDF8',
      backdrop: 'Acrylic'
    }
  }
]

/** WPF 颜色 #AARRGGBB / #RRGGBB → CSS rgba() */
export function wpfColor(hex: string): string {
  const h = hex.replace('#', '')
  const hasAlpha = h.length === 8
  const a = hasAlpha ? parseInt(h.slice(0, 2), 16) / 255 : 1
  const rgb = hasAlpha ? h.slice(2) : h
  const r = parseInt(rgb.slice(0, 2), 16)
  const g = parseInt(rgb.slice(2, 4), 16)
  const b = parseInt(rgb.slice(4, 6), 16)
  return `rgba(${r}, ${g}, ${b}, ${Math.round(a * 1000) / 1000})`
}

/** 把调色板展开为 CSS 自定义属性，供演示窗口使用 */
export function paletteVars(theme: ProductTheme, dark: boolean): Record<string, string> {
  const p = dark ? theme.dark : theme.light
  return {
    '--lw-bg': wpfColor(p.WindowBg),
    '--lw-edge-a': wpfColor(p.BorderTopLeft),
    '--lw-edge-b': wpfColor(p.BorderMid),
    '--lw-edge-c': wpfColor(p.BorderBottomRight),
    '--lw-text-1': wpfColor(p.TextPrimary),
    '--lw-text-2': wpfColor(p.TextSecondary),
    '--lw-text-3': wpfColor(p.TextMuted),
    '--lw-accent': wpfColor(p.Accent),
    '--lw-accent-soft': wpfColor(p.AccentSoftBg),
    '--lw-accent-border': wpfColor(p.AccentBorder),
    '--lw-hover': wpfColor(p.HoverBg),
    '--lw-selected': wpfColor(p.SelectedBg),
    '--lw-input': wpfColor(p.InputBg),
    '--lw-input-border': wpfColor(p.InputBorder),
    '--lw-badge': wpfColor(p.BadgeBg),
    '--lw-badge-border': wpfColor(p.BadgeBorder),
    '--lw-footer': wpfColor(p.FooterBg),
    '--lw-divider': wpfColor(p.Divider),
    '--lw-icon': wpfColor(p.IconFallback),
    '--lw-radius': `${theme.radius}px`
  }
}
