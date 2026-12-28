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

import { readFileSync } from 'node:fs'
import { join, dirname, relative, posix } from 'node:path'
import { fileURLToPath } from 'node:url'

import { failOn, idsOf, pagesOf, redirectStubs } from './site.mjs'
import { configuredSrcExclude } from './src-exclude.mjs'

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

// The archive is checked as well, and that is not ceremony: its links are rewritten from root-absolute to
// version-absolute by scripts/sync-archive.mjs, and one it fails to rewrite still resolves -- to the page at the
// same path in the *current* version. That is a different version's content under a frozen URL, and nothing else in
// the pipeline notices, because the page it lands on genuinely exists.
const pages = pagesOf(root).filter(({ file }) => !isExcluded(file))

const stubs = redirectStubs(pages)

const broken = []
const atStub = []
let checked = 0

for (const { file, address: base } of pages) {

	const text = readFileSync(file, 'utf8')
	const resolve = (target) => target.startsWith('/') ? target : posix.normalize(base + target)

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
	}
])

console.log(`All ${checked} anchor links resolve to a heading, and none of them lands on a redirect stub.`)
