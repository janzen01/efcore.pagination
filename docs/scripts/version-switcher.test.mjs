// Covers how the version switcher reads the path it builds its links from. On a page that does not exist that path
// is whatever the address bar holds, and the links must stay on this site all the same.

import { test } from 'node:test'
import assert from 'node:assert/strict'

import { readFileSync } from 'node:fs'

import { pageSegments } from '../.vitepress/theme/components/page-segments.mjs'

test('a page keeps its path, whether it exists or not', () => {
	assert.deepEqual(pageSegments('index.md'), ['index.md'])
	assert.deepEqual(pageSegments('404.md'), ['404.md'])
	assert.deepEqual(pageSegments('guide/upgrading/index.md'), ['guide', 'upgrading', 'index.md'])
	assert.deepEqual(pageSegments('v10.1.x/guide/no_such-page.md'), ['v10.1.x', 'guide', 'no_such-page.md'])
})

// The dollar forms are in the list because VitePress puts the link through String.replace as the replacement,
// where `$1` and `$&` stand for something else.
for (const path of [
	'',
	'...md',
	'guide/...md',
	'/example.com/x.md',
	'v10.1.x//example.com/x.md',
	'guide//index.md',
	'$1/example.com/x.md',
	'v10.1.x/$1/example.com/x.md',
	'$&/x/index.md',
	'\\example.com/x.md',
	'%5Cexample.com/x.md',
	'guide/x.md\n/example.com'
]) {
	test(`${JSON.stringify(path)} leads to the version's home page`, () => {
		assert.deepEqual(pageSegments(path), ['index.md'])
	})
}

// Taking a newer copy of the packaged component is how this call would get lost.
test('the component builds its links from those segments', () => {
	const component = readFileSync(new URL('../.vitepress/theme/components/VersionSwitcher.vue', import.meta.url), 'utf8')
	assert.match(component, /removeVersionSegments\(pageSegments\(router\.route\.data\.relativePath\)\)/)
})
