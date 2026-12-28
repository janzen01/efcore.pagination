<script setup lang="ts">
// Draws one ```mermaid block. The markdown rule in config.mts puts this component in the block's place, in
// every version, so the server renders an empty element and the diagram appears in the browser.
//
// `mount` is mermaid's own way to keep a diagram in an element: it measures the labels again once a web font
// finishes loading, and it puts the HTML labels in. An svg string from `render` holds only placeholders for them.
import type { Mermaid } from 'mermaid'
import { useData } from 'vitepress'
import { onMounted, shallowRef, useTemplateRef, watchEffect } from 'vue'

const { graph } = defineProps<{ graph: string }>()
const { isDark } = useData()
const element = useTemplateRef('element')
const mermaid = shallowRef<Mermaid>()

// Loaded here, so that a page without a diagram does not pay for it. Registering a plugin again is a no-op.
onMounted(async () => {
    const [{ default: loaded }, { htmlLabels }] = await Promise.all([
        import('mermaid'),
        import('@mermaid-js/plugin-html-labels')
    ])

    await loaded.registerPlugins([htmlLabels])
    mermaid.value = loaded
})

watchEffect((onCleanup) => {
    if (!mermaid.value || !element.value) return

    const mounted = mermaid.value.mount(element.value, decodeURIComponent(graph), {
        config: { theme: isDark.value ? 'dark' : 'default' }
    })

    onCleanup(() => mounted.destroy())
})
</script>

<template>
    <div ref="element" class="mermaid-diagram" />
</template>
