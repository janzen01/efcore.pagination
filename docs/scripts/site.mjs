// What the site config and the scripts beside this file have to agree on: the address the site is published at,
// which pages there are and where each is served, and how a page is read. Each of these used to have a copy per
// file, and copies drift without failing anything.

import { existsSync, readFileSync, readdirSync } from 'node:fs'
import { dirname, join, relative } from 'node:path'

// The published origin. It ends with a slash, like every address under it.
export const SITE = 'https://janzen01.github.io/efcore.pagination/'

// Its path, which every built URL carries in front.
export const BASE = new URL(SITE).pathname

export const filesIn = (dir) => readdirSync(dir, { withFileTypes: true })
	.flatMap((entry) => entry.isDirectory() ? filesIn(join(dir, entry.name)) : [join(dir, entry.name)])

// The versions scripts/sync-archive.mjs has generated under docs/archive. The directory name is the URL segment.
export const archivedVersions = (docs) => {
	const archive = join(docs, 'archive')

	return existsSync(archive)
		? readdirSync(archive, { withFileTypes: true }).filter((entry) => entry.isDirectory()).map((entry) => entry.name)
		: []
}

const addressOf = (from, prefix, file) => {
	const dir = relative(from, dirname(file)).replaceAll('\\', '/')
	return dir === '' ? `/${prefix}` : `/${prefix}${dir}/`
}

// Every markdown page with the address it is served at: docs/src at the site root, docs/archive/<version>/ at
// /<version>/.
export const pagesOf = (docs) => [
	{ dir: join(docs, 'src'), prefix: '' },
	...archivedVersions(docs).map((version) => ({ dir: join(docs, 'archive', version), prefix: `${version}/` }))
].flatMap(({ dir, prefix }) => filesIn(dir)
	.filter((file) => file.endsWith('.md'))
	.map((file) => ({ file, address: addressOf(dir, prefix, file) })))

const frontMatter = (text) => text.match(/^---\r?\n([\s\S]*?)\r?\n---/)?.[1] ?? ''

// The addresses among `pages` that only send the reader on. A stub is a page that meta-refreshes away in its own
// front matter -- only that block is read, so a page merely quoting the meta in its prose is not one. Derived rather
// than listed, so a stub added later is covered without anyone remembering to name it.
export const redirectStubs = (pages) => new Set(pages
	.filter(({ file }) => /http-equiv:\s*refresh/.test(frontMatter(readFileSync(file, 'utf8'))))
	.map(({ address }) => address))

const idCache = new Map()

// The ids a built page carries, or null when there is no such page. Read out of the build rather than derived from
// the markdown, because VitePress slugify is not GitHub slugify.
export const idsOf = (file) => {
	if (!idCache.has(file)) {
		idCache.set(file, existsSync(file)
			? new Set([...readFileSync(file, 'utf8').matchAll(/id="([^"]+)"/g)].map((match) => match[1]))
			: null)
	}

	return idCache.get(file)
}

// Reports every problem that has something to list, and only then ends the run: ending it at the first would hide
// the others until that one is fixed.
export const failOn = (problems) => {
	const found = problems.filter(({ lines }) => lines.length > 0)

	for (const { title, lines, advice } of found) {
		console.error(`\n${title}\n`)
		for (const line of lines) console.error(`  ${line}`)
		console.error(`\n${advice}\n`)
	}

	if (found.length > 0) process.exit(1)
}
