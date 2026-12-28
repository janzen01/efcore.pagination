// Materializes docs/archive/<version>/ from git, so the site can serve one frozen copy per released line.
//
// The archive is a build artifact, not repository content: it is gitignored and rebuilt before every `vitepress
// dev` and `vitepress build`. That is the whole point. A committed archive would put a second copy of all 26
// pages in the tree for every line ever released, and every grep, every editor search and every code-reading
// tool would then have to be told to ignore them. Generating instead means there is nothing to ignore.
//
// Why a copy per line exists at all: the URLs in this site ship inside the package READMEs, and nuget.org
// renders those per version forever. Every README from 10.1.0 on advertises `/v<major>.<minor>.x/...`, its own
// line, so each line has to stay published. The newest line needs no copy: `docs/src` is served at its address.
//
// The boundary is the *library's* breaking-change component, not the release number: within one line the third
// component only ever adds surface, so a frozen link can name something newer than the reader has, but never
// something that no longer exists. Removing needs a new line, which gets its own copy.
//
// The pages are archived exactly as they were released. Everything that has to become version-aware in them, a
// root-absolute link or the target of a redirect stub, is handled while the site is built (.vitepress/config.mts).
//
// Writes are idempotent: a file is only touched when its bytes change, and anything the run did not produce is
// pruned. That is what keeps a `docs:build` in one terminal from yanking the archive out from under a `docs:dev`
// in another.

import { execFileSync } from 'node:child_process'
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

import { configuredSrcExclude } from './src-exclude.mjs'

const docs = join(dirname(fileURLToPath(import.meta.url)), '..')
const root = join(docs, '..')
const archive = join(docs, 'archive')

// The released lines, newest first. A name is the URL segment verbatim, and it is frozen the moment a README
// advertising it reaches nuget.org, so it is never renamed and never dropped -- only added to.
//
// The first one is docs/src itself. That is correct in both places it matters: locally it is what you are editing, and
// in CI the deploy checks out the newest tag in the repository before it builds (docs-build.yml), so docs/src *is* that
// release. Every other line is archived from the newest release of the line, found at build time (see `newestOf`), so a
// servicing release reaches its archived copy with the next deploy and nobody edits this list.
export const versions = ['v11.0.x', 'v10.1.x', 'v10.0.x']

// `public/` is site chrome, served from the site root where one copy serves every version. `cs/` was an
// abandoned Czech landing page: it is gone from docs/src, so no `srcExclude` pattern covers it any more, but
// tags up to v10.0.3 still carry it and those archives would otherwise publish it as an English-locale page.
const ALWAYS_SKIPPED = ['cs/', 'public/']

/**
 * Whether a path relative to docs/src is kept out of an archived copy. `excluded` is a matcher over
 * docs-root-relative paths, which is the shape `srcExclude` is written in.
 */
export const isSkipped = (path, excluded) =>
	ALWAYS_SKIPPED.some((prefix) => path.startsWith(prefix)) || excluded(`src/${path}`)

const git = (args, options) => execFileSync('git', args, { cwd: root, maxBuffer: 1 << 28, ...options })

/**
 * Splits a `git cat-file --batch` stream into one buffer per requested object. Each answer is
 * `<sha> <type> <size>\n`, the bytes, then a newline, so the contents are found by length rather than by
 * scanning -- a blob may contain anything, header-shaped lines included.
 *
 * Refusing a non-`blob` answer is the point of the type check. Git reports an object it cannot produce as
 * `<sha> missing`, which has no size: read naively that yields an empty buffer for this file and leaves every
 * later one unaligned, so the run would archive a blank page and then die without naming anything.
 *
 * The sha in each header is checked against the one that was asked for. Positional mapping is the whole
 * mechanism here, and if it ever slipped every page's text would be written under a different page's URL --
 * both of them real pages, so `ignoreDeadLinks`, verify-anchors and verify-frozen-urls would all stay green.
 * Git answers one line per request, in order; this is what makes that an assumption the run can rely on.
 */
export const parseBatchStream = (stream, entries) => {
	const contents = []
	let offset = 0

	while (contents.length < entries.length) {
		const { sha, path } = entries[contents.length]
		const headerEnd = stream.indexOf(0x0a, offset)

		if (headerEnd === -1) {
			throw new Error(`git cat-file --batch stopped after ${contents.length} of ${entries.length} objects.`)
		}

		const header = stream.toString('utf8', offset, headerEnd)
		const [answered, type, rawSize] = header.split(' ')

		if (type !== 'blob') {
			throw new Error(`git cat-file --batch answered "${type}" for docs/src/${path}. ` +
				'A partial clone fetches blobs on demand and reports one missing when it cannot; clone without ' +
				'a filter, or run `git fetch` to bring the objects down.')
		}

		if (answered !== sha) {
			throw new Error(`git cat-file --batch answered for ${answered} where ${sha} ` +
				`(docs/src/${path}) was asked for. The responses are no longer in request order, so every ` +
				'file after this one would be archived under the wrong path.')
		}

		const size = Number(rawSize)

		// Checked because the failure is otherwise reported as something it is not: a non-numeric size makes
		// the offset NaN, the next read restarts from the top of the stream, and what surfaces is the sha
		// check complaining about response order -- sending the reader after a bug in git that is not there.
		if (!Number.isInteger(size) || size < 0) {
			throw new Error(`git cat-file --batch gave no usable size for docs/src/${path}: "${header}".`)
		}

		contents.push(stream.subarray(headerEnd + 1, headerEnd + 1 + size))
		offset = headerEnd + 1 + size + 1
	}

	return contents
}

const FETCH_TAGS = 'Fetch them with `git fetch --tags`, or in a workflow give actions/checkout `fetch-depth: 0`.'

// One `git ls-tree` and one `git cat-file --batch`, rather than a `git show` per file. `-z` keeps git from
// quoting a path it considers unusual, which would otherwise be sliced apart as if it were a plain name.
export const blobsAt = (ref) => {
	let listing

	// Only the ref lookup can fail for want of a shallow clone's missing tags, so only it carries that remedy.
	// Reading the blobs fails for its own reasons and says so itself; sharing one handler put the wrong advice
	// first, telling a reader to fetch tags they already had.
	try {
		listing = git(['ls-tree', '-r', '-z', ref, '--', 'docs/src']).toString('utf8')
	} catch (error) {
		throw new Error(`git could not read ${ref} -- a shallow clone has no tags, and this needs them. ` +
			`${FETCH_TAGS}\n\n${error.message}`)
	}

	const entries = listing
		.split('\0')
		.filter(Boolean)
		.map((record) => {
			const [meta, path] = record.split('\t')

			return { sha: meta.split(' ')[2], path: path.slice('docs/src/'.length) }
		})

	if (entries.length === 0) return []

	const stream = git(['cat-file', '--batch'], { input: `${entries.map(({ sha }) => sha).join('\n')}\n` })

	return parseBatchStream(stream, entries).map((contents, index) => [entries[index].path, contents])
}

// The release to archive a line from, out of its tags as git sorts them: newest first, with
// `versionsort.suffix=-` so a prerelease sorts below its own release (plain version order puts 11.0.0-rc.10
// above 11.0.0). The newest stable release wins; a line that has only prereleases so far gets the newest one.
export const newestOf = (tags) => tags.find((tag) => !tag.includes('-')) ?? tags[0]

const tagsOf = (line) => git(['-c', 'versionsort.suffix=-', 'tag', '-l', `${line}*`, '--sort=-v:refname'])
	.toString('utf8')
	.split('\n')
	.filter(Boolean)

// The tag an older line is archived from. The line's name ends with the `x` its tags have a number in place of.
const refOf = (version) => {
	const line = version.slice(0, -1)
	const found = newestOf(tagsOf(line))

	if (found === undefined) {
		throw new Error(`no tag starts with ${line} -- a shallow clone has no tags, and this needs them. ${FETCH_TAGS}`)
	}

	return found
}

const fail = (lines) => {
	for (const line of lines) console.error(line)
	process.exit(1)
}

const prune = (dir, files) => {
	if (!existsSync(dir)) return
	for (const entry of readdirSync(dir, { withFileTypes: true })) {
		const path = join(dir, entry.name)
		if (!entry.isDirectory()) {
			if (!files.has(path)) rmSync(path)
			continue
		}
		prune(path, files)
		if (readdirSync(path).length === 0) rmSync(path, { recursive: true })
	}
}

/**
 * Makes `dir` hold exactly `files`, a map of path to contents, and returns the paths it wrote. A file is written only
 * when its bytes changed, and whatever is not in the map goes, so a page that left a line, or a line that became the
 * newest one, cannot linger here and keep being published.
 *
 * The prune comes first. NTFS and APFS keep the old spelling of a name that is written again in another case, so a
 * page written before the old one is gone would land under the old name, and the prune would then delete it.
 */
export const writeArchive = (dir, files) => {
	prune(dir, files)

	const written = []

	for (const [path, contents] of files) {
		if (existsSync(path) && readFileSync(path).equals(contents)) continue
		mkdirSync(dirname(path), { recursive: true })
		writeFileSync(path, contents)
		written.push(path)
	}

	return written
}

const main = () => {

	const excluded = configuredSrcExclude()
	const files = new Map()
	const sources = []

	for (const version of versions.slice(1)) {

		let ref
		let entries
		try {
			ref = refOf(version)
			entries = blobsAt(ref)
			sources.push(`${version} from ${ref}`)
		} catch (error) {
			fail([
				`\nCannot read docs/src at ${ref ?? 'the newest tag'} for ${version}.\n`,
				`${error.message}\n`
			])
		}

		// `git ls-tree` exits 0 with no output for a ref that simply has no such path, so this is not an error
		// the catch above can see. It is a real possibility rather than paranoia: v10.0.0 predates this site
		// and carries nothing under docs/src, and the release checklist invites adding older lines.
		if (entries.length === 0) {
			fail([
				`\n${version} would be empty: ${ref} carries no files under docs/src.\n`,
				'A tag from before the VitePress site existed has nothing to archive -- v10.0.0 is one of those.\n' +
				'Drop the line from `versions`.\n'
			])
		}

		for (const [path, contents] of entries) {
			if (!isSkipped(path, excluded)) files.set(join(archive, version, path), contents)
		}

	}

	// The whole archive rather than each line, which is what drops a line that has left the list.
	writeArchive(archive, files)

	const pages = [...files.keys()].filter((file) => file.endsWith('.md')).length

	console.log(`Archived ${pages} pages across ${sources.length} versions (${sources.join(', ')}).`)

}

// Importable for scripts/sync-archive.test.mjs, which exercises the pure helpers above without the side effects.
if (process.argv[1] !== undefined && resolve(process.argv[1]) === resolve(fileURLToPath(import.meta.url))) main()
