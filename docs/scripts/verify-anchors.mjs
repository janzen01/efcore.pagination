// Fails the build when a cross-page link points at a heading that does not exist.
//
// `ignoreDeadLinks: false` catches a link to a missing *page*, but not a link to a missing *anchor* on a page
// that does exist -- so a renamed heading leaves working-looking links that land at the top of the right page
// and quietly drop the reader somewhere else. This walks the built HTML instead of the markdown, so it checks
// the ids VitePress actually emitted rather than the ids we assume it emits from a heading.
//
// That distinction is the point. VitePress's slugify is not GitHub's: `Keep a big table's page count cheap`
// becomes `keep-a-big-table-s-page-count-cheap` (the apostrophe becomes a dash, it is not dropped), and an
// em dash survives into the id verbatim -- `paginateselectmapasync-—-sql-then-finish-in-memory`. Both of
// those were already wrong in the site when this check was written.
//
// It also fails the build when a page links at a redirect stub. A stub keeps an address that already shipped
// inside a package README answering (see scripts/verify-frozen-urls.mjs); it exists for those external copies,
// never for navigation inside the site. Nothing else catches one: `ignoreDeadLinks` is satisfied because the stub
// is a real page, and the frozen-URL check reads only the READMEs. The reader gets "This page has moved" and a
// meta refresh to a section overview, from a page that is `noindex` and out of site search.
//
// And it fails the build when a built page links out of its own version, or to a page that is not there. Every page is
// published under its version, and an address without one moves on to the newest: a reader of an older version would
// leave it without being told, and nothing else notices, because the page they land on exists. A page that is not there
// can come from the navigation, whose links `ignoreDeadLinks` does not see.

import { existsSync, readFileSync } from 'node:fs'
import { join, dirname, relative, posix } from 'node:path'
import { fileURLToPath } from 'node:url'

import { SITE, failOn, idsOf, pagesOf, redirectStubs } from './site.mjs'
import { configuredSrcExclude } from './src-exclude.mjs'
import { versions } from './sync-archive.mjs'

// The argument is there for scripts/verify.test.mjs, which points this at a fixture. `srcExclude` is read from this
// site's own config either way.
const root = process.argv[2] ?? join(dirname(fileURLToPath(import.meta.url)), '..')
const dist = join(root, '.dist')

// A page `srcExclude` keeps out of the build emits no ids, so checking a fragment link written in one is
// guaranteed to fail -- a required-check failure on a file the config deliberately excludes. The patterns come
// from scripts/src-exclude.mjs, which is also what sync-archive.mjs uses: this file and that one and VitePress
// itself were reading the same option three different ways, and every disagreement was a page one tool treated
// as real and another did not. Paths are compared relative to docs/, which is what `srcExclude` is relative to
// -- the config sets no `srcDir`, so VitePress treats docs/ itself as the source root.
const excluded = configuredSrcExclude()

const isExcluded = (file) => excluded(relative(root, file).replaceAll('\\', '/'))

// The archive is checked as well: its pages are published at frozen addresses like the current ones.
const pages = pagesOf(root, versions[0]).filter(({ file }) => !isExcluded(file))

const published = new Set(pages.map(({ version }) => version))

const stubs = redirectStubs(pages)

// An in-site address in a built page, in a link or in the target of a redirect stub, without the site's own prefix.
const { origin, pathname } = new URL(SITE)
const ADDRESS = new RegExp(
	`(?:href="|url=)(?:${RegExp.escape(origin)})?${RegExp.escape(pathname.slice(0, -1))}(?:/([^"#?]*))?(?=["#?])`, 'g'
)

// The two places that lead to another version on purpose: the version menu, and the banner of a prerelease.
const ACROSS_VERSIONS = /<div class="(?:[^"]*VPVersionSwitcher[\s\S]*?<\/ul>|preview-banner[\s\S]*?<\/div>)/g

// Shared by every version and served from the site root: the icon, and what the build puts in assets/.
const isFile = (path) => /\.(?!html$)[a-z0-9]+$/i.test(path)

// Why a page of `version` must not name this address, or undefined when it may.
const wrongAddress = (path, version) => {
	if (isFile(path)) return undefined

	const [segment] = path.split('/')
	if (segment !== version) return published.has(segment) ? 'another version' : 'no version'

	return existsSync(join(dist, path, 'index.html')) || existsSync(join(dist, `${path}.html`)) ? undefined : 'no such page in the build'
}

const broken = []
const atStub = []
const misled = []
let checked = 0

for (const { file, version, address: base } of pages) {

	const text = readFileSync(file, 'utf8')

	// A root-absolute link stays in the version of its page unless it names one, which is how the site is built.
	const resolve = (target) => {
		if (!target.startsWith('/')) return posix.normalize(base + target)
		return published.has(target.split('/')[1]) ? target : `/${version}${target}`
	}

	// Markdown links carrying a fragment. Bare `#anchor` means this page.
	for (const [, href] of text.matchAll(/\]\(([^)\s]*#[^)\s]+)\)/g)) {

		// An external link brings its own fragment. Resolved as a site path it asks for a page like
		// `guide/https:/www.rfc-editor.org/rfc/rfc8288` and fails the build on a link that is perfectly
		// fine -- and since this now walks the archive, such a link inside a frozen tag would redden a
		// required check with no file in the working tree to edit. The stub loop below already skips these.
		if (/^[a-z][a-z0-9+.-]*:/i.test(href)) continue

		const [target, anchor] = href.split('#')
		const resolved = target === '' ? base : resolve(target)
		const page = (resolved.replace(/\/+$/, '') || '/').slice(1)

		const ids = idsOf(join(dist, page, 'index.html'))
		checked++

		if (ids === null) broken.push(`${relative(root, file)} -> ${href}   (no such page in the build)`)
		else if (!ids.has(anchor)) broken.push(`${relative(root, file)} -> ${href}   (page exists, heading does not)`)

	}

	// Every in-site link, fragment or not: none of them may land on a redirect stub.
	for (const [, href] of text.matchAll(/\]\(([^)\s]+)\)/g)) {

		if (href.startsWith('#') || /^[a-z][a-z0-9+.-]*:/i.test(href)) continue

		const resolved = resolve(href.split('#')[0])
		const address = resolved.endsWith('/') ? resolved : `${resolved}/`

		if (stubs.has(address) && base !== address) atStub.push(`${relative(root, file)} -> ${href}   (${address})`)

	}

	const html = join(dist, base, 'index.html')
	const own = existsSync(html) ? readFileSync(html, 'utf8').replace(ACROSS_VERSIONS, '') : ''

	for (const [, path = ''] of own.matchAll(ADDRESS)) {
		const reason = wrongAddress(path, version)
		if (reason) misled.push(`${relative(root, file)} -> /${path}   (${reason})`)
	}

}

failOn([
	{
		title: 'These links point at headings that were not emitted:',
		lines: broken,
		advice: 'Check the id in .dist -- VitePress slugify is not GitHub slugify.'
	},
	{
		title: 'These links point at a redirect stub instead of at the page they mean:',
		lines: atStub,
		advice: 'A stub exists so an address already published in a package README keeps answering. Link at the\n' +
			'page that holds the content -- the stub is noindex, out of site search, and shows an interstitial.'
	},
	{
		title: 'These built pages link out of their own version, or to a page that is not there:',
		lines: [...new Set(misled)],
		advice: 'Write the link root-relative and without a version (`/guide/`): it gets the version of its page when the\n' +
			'site is built. A page that is not there and no text links is in the navigation.'
	}
])

console.log(
	`All ${checked} anchor links resolve to a heading, no link lands on a redirect stub, and every in-site link stays in its version.`
)
