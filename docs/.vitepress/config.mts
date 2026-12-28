import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { defineVersionedConfig } from '@viteplus/versions'
import type { DefaultTheme } from 'vitepress'
import rootNavigation from '../src/navigation.json' with { type: 'json' }
import { navigationIn, versionedNavigation } from '../scripts/navigation.mjs'
import { archivedVersions, BASE, pagesOf, publishUnversioned, redirectStubs, SITE } from '../scripts/site.mjs'
import { versions } from '../scripts/sync-archive.mjs'

// docs/src is the newest line and is served at /<current>/. Every older released line is served from its own copy under
// docs/archive/<version>/, generated before the build by scripts/sync-archive.mjs. The plugin discovers them by reading
// that directory, and the directory name is the URL segment verbatim.
const docs = fileURLToPath(new URL('..', import.meta.url))
const archived = archivedVersions(docs)
const [current, stable] = versions

// Which release this build is, for the preview banner and the version menu. The newest line before the current one is
// what a preview points readers at as the stable one.
const version = /<Version>([^<]+)<\/Version>/.exec(readFileSync(new URL('../../Directory.Build.props', import.meta.url), 'utf8'))![1]
const release = { version, prerelease: version.includes('-'), stable }

// A page that asks not to be indexed must not also name itself authoritative: the two are contradictory
// signals, and the redirect stubs already say it three ways (robots, site search, sitemap).
const noindexed = (head: unknown[][] = []) =>
    head.some(([, attrs]) => (attrs as { name?: string, content?: string })?.name === 'robots'
        && String((attrs as { content?: string })?.content ?? '').includes('noindex'))

// The site's URLs ship inside the package READMEs on nuget.org, which nuget.org renders per version
// forever. The obligation is that each of them keeps answering -- not that this file keeps owning them.
// A page may move; what has to stay behind is something published at the old path, either the page itself
// or a redirect stub (a markdown file whose `head` sets `http-equiv: refresh`). What breaks the promise is
// publishing nothing there, which is what happens by accident: renaming `<name>/index.md` to `<name>.md`
// builds `<name>.html`, and GitHub Pages serves that at `/guide/<name>` but 404s at `/guide/<name>/`.
// `docs/scripts/verify-frozen-urls.mjs` fails the build when one of these paths has nothing behind it.
// Four of them are now redirect stubs rather than pages: query-string, recipes, aspnetcore and
// providers-and-types moved into the Reference, Cookbook and Integrations sections.
//
// The stubs of every version. They must keep being published, but they carry `robots: noindex` and must not be
// advertised in the sitemap -- submitting a URL and then telling the crawler to ignore it is a contradiction
// search consoles report back as one.
const stubs = redirectStubs(pagesOf(docs, current))

// Registered in .vitepress/theme/index.ts. Unlike the built-in dropdown this keeps the reader on the page they were
// reading, which is the whole point when the link that brought them here came out of a package README and names a
// specific page. It goes into every version's nav -- see scripts/navigation.mjs. While the newest release is a
// prerelease its line is labeled as one: `latest` would suggest it is the release a reader should install.
const versionSwitcher = {
    component: 'VersionSwitcher',
    props: { latestLabel: release.prerelease ? 'preview' : 'latest' }
}

const navigation = versionedNavigation(
    rootNavigation,
    archived
        .map((segment) => [segment, navigationIn(join(docs, 'archive', segment))] as const)
        .filter(([, own]) => own !== undefined),
    versionSwitcher
)

const config = defineVersionedConfig({
    title: 'Janzen.Pagination',
    description: 'Dynamic, configuration-driven pagination, filtering and sorting for EF Core and ASP.NET Core',

    // Project page, not a user page: everything is served under the repository name.
    base: BASE,
    lang: 'en-US',
    outDir: './.dist',

    // `srcDir` is deliberately absent. @viteplus/versions reads it as the root *containing* `sources` and
    // `archive`, so `./src` would send it looking for docs/src/src and throw at startup. The cost is that
    // VitePress now treats docs/ itself as the source root, which is why `srcExclude` below is rooted there
    // and has to keep out the stray planning notes that live at docs/*.md and are gitignored.

    // `sources` is served at /<current>/ and each subfolder of `archive` at /<name>/. The site root serves the current
    // home page. `versionSwitcher` is false because the built-in dropdown always lands on a version's home page -- the
    // VersionSwitcher component in the nav keeps the reader on the page they were reading. `canonical` is false because
    // the plugin would name the newest version's page as the original of every older one -- see `transformPageData`.
    versionsConfig: {
        current,
        sources: 'src',
        archive: 'archive',
        versionSwitcher: false,
        canonical: false
    },

    // The pages of the current line answer at their addresses without a version as well.
    buildEnd: ({ outDir }) => publishUnversioned(outDir, current),

    // Rooted at docs/, not docs/src/, because of the missing `srcDir` above.
    // `*.md` keeps out the local planning notes dropped at the top of docs/: they are gitignored, so they
    // exist on a maintainer's machine and not in CI, and without this the two builds would differ.
    // `.dist` and `.vitepress/cache` are inside the source root for the same reason, and nothing else covers
    // them -- VitePress's own default ignores `**/node_modules/**` and `**/dist/**`, and this output directory
    // is `.dist`. They hold no markdown today; one `.md` left in `src/public/` would be copied into `.dist`
    // by a build and become a page at the site root on the next one, archived under every version with it.
    srcExclude: ['*.md', '.dist', '.vitepress/cache'],

    // GitHub Pages serves /foo from foo.html without a redirect, so extension-less links are safe here.
    cleanUrls: true,

    // GitHub Pages answers a page at three addresses -- `/x/`, `/x/index` and `/x/index.html` -- and a page of the
    // current line answers without its version too. One canonical tag per built file covers all of them.
    // Archived pages point at themselves, not at the newest line: they are a different version's content.
    //
    // A redirect stub has no canonical. Its target is written without a version, and gets the one of its own page here:
    // left as it is, the stub of an older line would send the reader to the newest one.
    transformPageData(pageData) {
        const head = pageData.frontmatter.head ?? []
        const route = pageData.relativePath.replace(/(^|\/)index\.md$/, '$1').replace(/\.md$/, '')

        for (const [, attrs] of head) {
            if (attrs?.['http-equiv'] !== 'refresh') continue
            attrs.content = attrs.content.replace(`url=${BASE}`, `url=${BASE}${route.split('/')[0]}/`)
        }

        if (noindexed(head)) return

        pageData.frontmatter.head = [...head, ['link', { rel: 'canonical', href: `${SITE}${route}` }]]
    },

    // VitePress only emits sitemap.xml when a hostname is set. The base belongs in it: these URLs are
    // advertised in PackageProjectUrl and in all four package READMEs on nuget.org. Every version is submitted: each is
    // different content, and with a preview as the current line, /v10.1.x/ is where the stable documentation lives.
    // Redirect stubs are dropped in every version.
    sitemap: {
        hostname: SITE,
        transformItems: (items) => items.filter((item) => !stubs.has(`/${item.url}`))
    },

    // A dead link fails the build. With cross-page links written by hand, that is the only thing standing
    // between a renamed heading and a guide that quietly points at nothing.
    ignoreDeadLinks: false,

    lastUpdated: true,

    head: [
        ['link', { rel: 'icon', type: 'image/svg+xml', href: `${BASE}icon.svg` }],
        ['meta', { name: 'theme-color', content: '#512BD4' }]
    ],

    // A ```mermaid block becomes theme/components/MermaidDiagram.vue, which draws it in the browser.
    markdown: {
        config(md) {
            const fence = md.renderer.rules.fence!
            md.renderer.rules.fence = (tokens, index, ...rest) =>
                tokens[index].info.trim() === 'mermaid'
                    ? `<MermaidDiagram graph="${encodeURIComponent(tokens[index].content)}" />`
                    : fence(tokens, index, ...rest)
        }
    },

    // Nolebase enhanced-readabilities ships raw .vue in its dist, so Vite has to bundle it for SSR rather
    // than let Node require it -- Node cannot load a .vue file. Both halves are needed: without `exclude`
    // the dev server pre-bundles it and the menu never mounts, without `noExternal` the production build
    // fails while rendering.
    // @viteplus/versions ships its components the same way, so it needs the same pairing.
    vite: {
        // VitePress resolves the public directory as `resolve(srcDir, vite.publicDir || 'public')`, and dropping
        // `srcDir` moved srcDir from docs/src to docs -- which silently stopped publishing docs/src/public and
        // took the favicon and the logo with it. Named here rather than moving the directory, so that one copy
        // keeps serving every version from the site root.
        publicDir: 'src/public',

        optimizeDeps: {
            exclude: ['@nolebase/vitepress-plugin-enhanced-readabilities/client', '@viteplus/versions']
        },
        ssr: {
            noExternal: [/@nolebase\//, /@viteplus\//]
        }
    },

    themeConfig: {
        logo: '/icon.svg',

        // Every version indexes itself, and nothing more is needed: the plugin gives each version its own locale,
        // and VitePress builds one index per locale -- so a search on /v10.0.x/ only ever sees /v10.0.x/.
        search: { provider: 'local' },
        socialLinks: [{ icon: 'github', link: 'https://github.com/janzen01/efcore.pagination' }],
        // `:path` is substituted with VitePress's `filePath`, which is relative to `srcDir` -- and dropping
        // `srcDir` above moved that from `guide/index.md` to `src/guide/index.md`. So the pattern stops at
        // `docs/`: leaving the old `docs/src/` here spells every link `docs/src/src/...`, which is a GitHub
        // 404 on every page, and nothing in `docs:build` reads an edit link to notice.
        editLink: {
            pattern: 'https://github.com/janzen01/efcore.pagination/edit/master/docs/:path',
            text: 'Edit this page on GitHub'
        },
        footer: {
            message: 'Released under the MIT License.',
            copyright: 'Copyright © Lubos Jansky'
        },

        // docs/src/navigation.json, keyed per version. The plugin's types describe only the flat form, so the
        // keyed one is cast; the shape it accepts is documented in scripts/navigation.mjs.
        nav: navigation.nav as unknown as DefaultTheme.NavItem[],
        sidebar: navigation.sidebar,
        outline: { level: [2, 3], label: 'On this page' },

        // Read by PreviewBanner.vue. VitePress passes unknown themeConfig keys through.
        release
    }
})

// An archived page is docs/src as it stood at a tag, so "Edit this page on GitHub" would open the file living
// at that path on master today -- different content, from a line the reader deliberately is not reading, with
// no way to tell from the page that it happened. The plugin gives every version its own locale, which is where
// the inherited link has to be switched off.
for (const version of archived) {
    const locale = config.locales?.[version]
    if (locale) (locale.themeConfig ??= {}).editLink = false
}

export default config
