import { h } from 'vue'

import DefaultTheme from 'vitepress/theme'

import {
    NolebaseEnhancedReadabilitiesMenu,
    NolebaseEnhancedReadabilitiesScreenMenu
} from '@nolebase/vitepress-plugin-enhanced-readabilities/client'

import '@nolebase/vitepress-plugin-enhanced-readabilities/client/style.css'

import VersionSwitcher from '@viteplus/versions/components/version-switcher.component.vue'

import MermaidDiagram from './components/MermaidDiagram.vue'
import PreviewBanner from './components/PreviewBanner.vue'

import './mermaid.css'

// The default theme, plus the stylesheet next to this file and the components below. MermaidDiagram is what the
// markdown rule in config.mts turns a ```mermaid block into.
//
// Nolebase enhanced-readabilities adds a reading-preferences menu: Layout Switch, which lets a reader
// widen the content to full width -- worth having on a reference site whose pages carry wide SQL blocks
// and eight-column tables -- and Spotlight, which dims everything but the line under the cursor. Both are
// per-reader and persisted client-side; nothing about the published pages changes.
//
// VersionSwitcher is referenced by name from the nav in config.mts (`{ component: 'VersionSwitcher' }`), which
// is why it has to be registered globally here rather than imported where it is used.
//
// PreviewBanner sits above the content of every page -- the doc layout and the home layout each have their own
// slot for it -- and renders only in the current line while its release is a prerelease.
export default {
    extends: DefaultTheme,
    Layout: () =>
        h(DefaultTheme.Layout, null, {
            'nav-bar-content-after': () => h(NolebaseEnhancedReadabilitiesMenu),
            'nav-screen-content-after': () => h(NolebaseEnhancedReadabilitiesScreenMenu),
            'doc-before': () => h(PreviewBanner),
            'home-hero-before': () => h(PreviewBanner)
        }),
    enhanceApp: ({ app }) => {
        app.component('MermaidDiagram', MermaidDiagram)
        app.component('VersionSwitcher', VersionSwitcher)
    }
}
