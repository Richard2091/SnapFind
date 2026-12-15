<script setup lang="ts">
defineProps<{ kind: 'folder' | 'doc' | 'pdf' | 'xls' | 'video' | 'app' | 'calc' | 'cmd' | 'code' }>()

const docColors: Record<string, [string, string]> = {
  doc: ['#2b7cd3', 'W'],
  pdf: ['#e0443e', 'PDF'],
  xls: ['#1f9d55', 'X'],
  video: ['#8b5cf6', '▶'],
  code: ['#0d9488', '</>']
}
</script>

<template>
  <svg v-if="kind === 'folder'" class="g" viewBox="0 0 24 24" aria-hidden="true">
    <path d="M3 6.5A1.5 1.5 0 0 1 4.5 5h4.4l2 2h8.6A1.5 1.5 0 0 1 21 8.5V9H3z" fill="#e8a723" />
    <path d="M3 8.5h18v9A1.5 1.5 0 0 1 19.5 19h-15A1.5 1.5 0 0 1 3 17.5z" fill="#fbbf24" />
    <path d="M3 8.5h18v1.2H3z" fill="#fde68a" opacity=".7" />
  </svg>
  <svg v-else-if="kind === 'app'" class="g" viewBox="0 0 24 24" aria-hidden="true">
    <rect x="3" y="3" width="18" height="18" rx="5" fill="#4f46e5" />
    <path d="M8 12.5 11 15.5 16.5 9" stroke="#fff" stroke-width="2" fill="none" stroke-linecap="round" stroke-linejoin="round" />
  </svg>
  <svg v-else-if="kind === 'calc'" class="g" viewBox="0 0 24 24" aria-hidden="true">
    <rect x="4" y="3" width="16" height="18" rx="3.5" fill="var(--lw-accent, #0067c0)" />
    <rect x="7" y="6" width="10" height="3.5" rx="1" fill="#fff" opacity=".92" />
    <g fill="#fff" opacity=".9">
      <circle cx="8.5" cy="13" r="1.1" /><circle cx="12" cy="13" r="1.1" /><circle cx="15.5" cy="13" r="1.1" />
      <circle cx="8.5" cy="17" r="1.1" /><circle cx="12" cy="17" r="1.1" /><circle cx="15.5" cy="17" r="1.1" />
    </g>
  </svg>
  <svg v-else-if="kind === 'cmd'" class="g" viewBox="0 0 24 24" aria-hidden="true">
    <rect x="3" y="4" width="18" height="16" rx="3.5" fill="#334155" />
    <path d="m7.5 9.5 3 2.5-3 2.5M12.5 15h4" stroke="#e2e8f0" stroke-width="1.8" fill="none" stroke-linecap="round" stroke-linejoin="round" />
  </svg>
  <svg v-else class="g" viewBox="0 0 24 24" aria-hidden="true">
    <path d="M6.5 2.5h7.8L19 7.2v12.8a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 5 20V4a1.5 1.5 0 0 1 1.5-1.5z" fill="#f8fafc" stroke="#cbd5e1" stroke-width=".8" />
    <path d="M14.3 2.5V6a1.2 1.2 0 0 0 1.2 1.2H19" fill="#e2e8f0" stroke="#cbd5e1" stroke-width=".8" />
    <rect x="2.6" y="11" width="12.4" height="7.4" rx="1.6" :fill="docColors[kind]?.[0] ?? '#64748b'" />
    <text x="8.8" y="16.35" text-anchor="middle" font-size="5" font-weight="700" fill="#fff" font-family="Segoe UI, Arial, sans-serif">{{ docColors[kind]?.[1] ?? '' }}</text>
  </svg>
</template>

<style scoped>
.g {
  width: 20px;
  height: 20px;
  display: block;
}
</style>
