<script setup lang="ts">
// Shown in the current line while its release is a prerelease. The site root and every address without a version open
// the newest release of any line, so during a new major's preview a reader arriving from a bare URL -- or from an older
// package whose project link still names the root -- would otherwise take preview documentation for the release they
// installed. The newer packages point at their own versioned copy and never land here by accident.
//
// Only in the current line: a banner on an older one would call a stable line's own pages a preview. The data is
// `themeConfig.release`, derived in config.mts.
import { computed } from 'vue'
import { useData, withBase } from 'vitepress'
import { useVersion } from '@viteplus/versions/version'

const { theme } = useData()
const { isLatest } = useVersion()

const release = computed(() => theme.value.release)
const visible = computed(() => isLatest.value && release.value?.prerelease && release.value?.stable !== undefined)
</script>

<template>
    <div v-if="visible" class="preview-banner">
        This is the documentation for <strong>{{ release.version }}</strong>, a prerelease. The stable line is
        <a :href="withBase(`/${release.stable}/`)">{{ release.stable }}</a>.
    </div>
</template>

<style scoped>
.preview-banner {
    margin: 0 0 24px;
    padding: 8px 16px;
    border-left: 4px solid var(--vp-c-warning-1);
    border-radius: 8px;
    background-color: var(--vp-c-warning-soft);
    color: var(--vp-c-text-1);
    font-size: 14px;
    line-height: 24px;
}

.preview-banner a {
    color: var(--vp-c-brand-1);
    font-weight: 500;
    text-decoration: underline;
}
</style>
