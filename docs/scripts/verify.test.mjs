// Covers the verifiers that end `docs:build` from outside: each case starts the real script against a small
// fixture tree and reads its exit code and its message, because that is all the build gets from it. A verifier
// that stops failing looks exactly like a site with nothing wrong.

import { test } from 'node:test'
import assert from 'node:assert/strict'

import { spawnSync } from 'node:child_process'
import { mkdirSync, mkdtempDisposableSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

import { SITE } from './site.mjs'
import { versions } from './sync-archive.mjs'

// Runs a script against a tree given as `path -> contents`, its docs root being the tree's `docs`.
const run = (script, files) => {
	using root = mkdtempDisposableSync(join(tmpdir(), 'janzen-verify-'))

	for (const [path, contents] of Object.entries(files)) {
		const file = join(root.path, path)
		mkdirSync(dirname(file), { recursive: true })
		writeFileSync(file, contents)
	}

	const { status, stdout, stderr } = spawnSync(
		process.execPath,
		[fileURLToPath(new URL(script, import.meta.url)), join(root.path, 'docs')],
		{ encoding: 'utf8' }
	)

	return { status, output: stdout + stderr }
}

const passes = ({ status, output }, ...expected) => {
	assert.equal(status, 0, output)
	for (const text of expected) assert.ok(output.includes(text), `"${text}" is not in:\n${output}`)
}

// The stack trace is refused because a crash exits with 1 as well: without its own exit a check can still end the
// script that way, on the very page it was meant to report.
const fails = ({ status, output }, ...expected) => {
	assert.equal(status, 1, output)
	assert.doesNotMatch(output, /^ +at /m)
	for (const text of expected) assert.ok(output.includes(text), `"${text}" is not in:\n${output}`)
}

const frozenUrls = (files) => run('./verify-frozen-urls.mjs', files)

// The addresses a run reports as released, `[page, anchor]` each. Only those: an address the fixture's own READMEs
// name carries the README instead, and counting it would hide one entry that left the frozen lists.
const released = ({ output }) => [...output.matchAll(/^ {2}(\S+) {3}\(released in \S+\)$/gm)]
	.map(([, url]) => url.slice(SITE.length).split('#'))

const pageAt = (address) => `docs/.dist/${address}index.html`

// The complete tree is built from what the script itself asks for, so the frozen lists are not copied here: an empty
// build names every page, and a build of empty pages names every heading.
const readmes = {
	'README.md': `[guide](${SITE}guide/)`,
	'Directory.Build.props': `<PackageProjectUrl>${SITE}</PackageProjectUrl>`,
	'src/Package/README.md': `[guide](${SITE}guide/)`
}

const emptyBuild = frozenUrls(readmes)
const pages = released(emptyBuild).map(([address]) => address)

const withoutHeadings = { ...readmes, ...Object.fromEntries(pages.map((address) => [pageAt(address), ''])) }

const emptyPages = frozenUrls(withoutHeadings)
const headings = released(emptyPages)

const complete = { ...withoutHeadings }
for (const [address, anchor] of headings) complete[pageAt(address)] += `<h2 id="${anchor}"></h2>`

test('an empty build names every frozen page, and empty pages every frozen heading', () => {
	fails(emptyBuild, 'missing from the build')
	fails(emptyPages, 'name a heading the build did not emit')

	// The lists of this release line, as they are today. An entry is only ever added, and the count goes up with it.
	assert.equal(pages.length, 50)
	assert.equal(headings.length, 25)
})

test('a build with every frozen page and heading passes', () => {
	passes(
		frozenUrls(complete),
		`All ${pages.length} advertised URLs are present`,
		`all ${headings.length} deep-linked headings exist`
	)
})

test('a frozen page built as <name>.html fails', () => {
	const { [pageAt('guide/recipes/')]: page, ...rest } = complete

	fails(frozenUrls({ ...rest, 'docs/.dist/guide/recipes.html': page }), 'missing from the build', `${SITE}guide/recipes/ `)
})

test('a README or project URL that names a page the build lacks fails', () => {
	fails(
		frozenUrls({ ...complete, 'src/Package/README.md': `[gone](${SITE}guide/gone/)` }),
		'missing from the build', `${SITE}guide/gone/   (src/Package/README.md)`
	)
	fails(
		frozenUrls({ ...complete, 'README.md': `[gone](${SITE}guide/gone/)` }),
		'missing from the build', `${SITE}guide/gone/   (README.md)`
	)
	fails(
		frozenUrls({ ...complete, 'Directory.Build.props': `<PackageProjectUrl>${SITE}v99.0.x/</PackageProjectUrl>` }),
		'missing from the build', `${SITE}v99.0.x/   (Directory.Build.props)`
	)
})

test('a README URL without the trailing slash fails', () => {
	fails(
		frozenUrls({ ...complete, 'src/Package/README.md': `[guide](${SITE}guide)` }),
		'not page addresses', `${SITE}guide `
	)
})

test('a README fragment without a matching id fails', () => {
	fails(
		frozenUrls({ ...complete, 'src/Package/README.md': `[gone](${SITE}guide/#gone)` }),
		'name a heading the build did not emit', `${SITE}guide/#gone `
	)
})

test('a redirect stub has to point at a page that is built', () => {
	const stubTo = (target) => frozenUrls({
		...complete,
		[pageAt('guide/aspnetcore/')]: `<meta http-equiv="refresh" content="0; url=/efcore.pagination/${target}">`
	})

	fails(stubTo('integrations/gone/'), 'did not publish', '/efcore.pagination/integrations/gone/')
	passes(stubTo('integrations/aspnetcore/'))
})

test('one run reports everything that is wrong', () => {
	const { [pageAt('guide/recipes/')]: page, ...rest } = complete
	const [address, anchor] = headings[0]
	const result = frozenUrls({
		...rest,
		'README.md': `[guide](${SITE}guide)`,
		[pageAt(address)]: '<meta http-equiv="refresh" content="0; url=/efcore.pagination/gone/">'
	})

	fails(
		result, 'not page addresses', `${SITE}guide/recipes/ `, `${address}   ->   /efcore.pagination/gone/`,
		`${SITE}${address}#${anchor} `
	)
})

const anchors = (files) => run('./verify-anchors.mjs', files)

const [current] = versions

const built = (version, page) => `docs/.dist/${version}/${page}/index.html`

// Two pages, in the current version and archived. The heading `current` is only in the current one, so a link checked
// against the wrong version's page is told from one checked against its own.
const site = {
	'docs/src/a/index.md': '[b](../b/#shared)',
	'docs/src/b/index.md': '# B',
	'docs/archive/v1.0.x/b/index.md': '# B',
	[built(current, 'a')]: '',
	[built(current, 'b')]: '<h1 id="shared"></h1><h2 id="current"></h2>',
	[built('v1.0.x', 'b')]: '<h1 id="shared"></h1>'
}

test('a link to a heading that exists passes', () => {
	// The count is what tells this from a run that found nothing to check, which passes as well.
	passes(anchors(site), 'All 1 anchor links')
	passes(anchors({ ...site, 'docs/src/a/index.md': '# A' }), 'All 0 anchor links')
})

test('a missing heading and a missing page are reported by one run', () => {
	fails(
		anchors({ ...site, 'docs/src/a/index.md': '[b](../b/#gone)\n[c](/c/#shared)\n[here](#gone)' }),
		'-> ../b/#gone   (page exists, heading does not)', '-> /c/#shared   (no such page in the build)',
		'-> #gone   (page exists, heading does not)'
	)
})

test('a link to a redirect stub fails, with nothing else wrong', () => {
	const result = anchors({
		...site,
		'docs/src/a/index.md': '[old](../old/)\n[old](/old)\n[old](../old/#shared)',
		[built(current, 'old')]: '<h1 id="shared"></h1>',
		'docs/src/old/index.md': '---\nhead:\n  - - meta\n    - http-equiv: refresh\n      content: 0; url=/efcore.pagination/b/\n---\n'
	})

	const stub = `(/${current}/old/)`

	fails(result, 'point at a redirect stub', `-> ../old/   ${stub}`, `-> /old   ${stub}`, `-> ../old/#shared   ${stub}`)
	assert.ok(!result.output.includes('were not emitted'), result.output)
})

test('a broken fragment inside an archived version fails', () => {
	// The target exists in the current version, so only a check against the archived page can refuse it. A
	// root-absolute link means the version it is written in, as it does on the built site.
	fails(
		anchors({
			...site,
			'docs/archive/v1.0.x/a/index.md': '[b](/v1.0.x/b/#current)\n[b](../b/#current)\n[b](/b/#current)'
		}),
		'-> /v1.0.x/b/#current   (page exists, heading does not)', '-> ../b/#current   (page exists, heading does not)',
		'-> /b/#current   (page exists, heading does not)'
	)
})

test('a built page that links out of its version, or to a page that is not there, fails', () => {
	const pageWith = (html) => anchors({ ...site, 'docs/archive/v1.0.x/a/index.md': '# A', [built('v1.0.x', 'a')]: html })
	const base = '/efcore.pagination'

	for (const [html, reported] of [
		[`<a href="${base}/b/">b</a>`, '/b/   (no version)'],
		[`<a href="${SITE}b/#shared">b</a>`, '/b/   (no version)'],
		[`<a href="${SITE.slice(0, -1)}">site</a>`, '/   (no version)'],
		[`<meta http-equiv="refresh" content="0; url=${base}/b/">`, '/b/   (no version)'],
		[`<a href="${base}/${current}/b/">b</a>`, `/${current}/b/   (another version)`],
		[`<a href="${SITE}${current}/b/">b</a>`, `/${current}/b/   (another version)`],
		[`<a href="${base}/v1.0.x/gone/">gone</a>`, '/v1.0.x/gone/   (no such page in the build)']
	]) {
		fails(pageWith(html), 'link out of their own version', `archive/v1.0.x/a/index.md -> ${reported}`)
	}

	// The version menu and the banner of a prerelease lead to another version on purpose, and what follows them does not.
	const menu = `<div class="VPFlyout VPVersionSwitcher"><ul><a href="${base}/${current}/a/index">menu</a></ul></div>`
	const banner = `<div class="preview-banner">stable: <a href="${base}/${current}/">stable</a></div>`

	passes(pageWith(
		`${menu}${banner}<link href="${base}/icon.svg"><link href="${base}/assets/style.abc.css"><a href="${SITE}v1.0.x/b/">b</a>` +
		`<a href="${base}/v1.0.x/b/index#shared">b</a><a href="https://github.com/janzen01${base}">code</a>`
	))
	fails(pageWith(`${menu}${banner}<a href="${base}/${current}/b/">b</a>`), `/${current}/b/   (another version)`)
})

test('an external link with a fragment is ignored', () => {
	passes(
		anchors({ ...site, 'docs/src/b/index.md': '[RFC 8288](https://www.rfc-editor.org/rfc/rfc8288#section-3)' }),
		'All 1 anchor links'
	)
})
