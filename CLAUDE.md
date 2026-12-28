# Janzen.Pagination (EF Core + ASP.NET Core pagination library)

Dynamic, configuration-driven **pagination, filtering and sorting** for **Entity Framework Core** and **ASP.NET Core**,
shipped as four composable NuGet packages (`Janzen.Pagination.*`). **net11.0-only**, C# 15, nullable-enabled.
This is the **11.x** line; the **10.x** line is serviced on `release/10.x`. Prereleases carry a `-preview.N` or
`-rc.N` suffix (see *Versioning* below).

> **Machine setup** (prerequisites, restore, build, graphify) lives in **[SETUP.md](SETUP.md)** — not repeated here.
> **Consumer documentation** — the query-string contract, every builder method, the projection strategies and the
> `400` catalog — lives in **[docs/src/guide/](docs/src/guide/)** and is published at
> **<https://janzen01.github.io/efcore.pagination/>**. Behavior described there is the published contract:
> change the behavior, change the guide in the same commit.
> This file is for *working in the code*.

## The documentation site
`docs/` is a **VitePress** project published to GitHub Pages by [.github/workflows/docs.yml](.github/workflows/docs.yml).
Sources live in `docs/src`, the build lands in `docs/.dist`, config is
[docs/.vitepress/config.mts](docs/.vitepress/config.mts), package manager is **pnpm** pinned through
`packageManager` in [docs/package.json](docs/package.json).
- **Settings → Pages → Source must be "GitHub Actions"**, not "deploy from a branch". That is repository
  state no file here can set, `actions/configure-pages` will not flip it (its `enablement` input defaults to
  `false`), and `actions/deploy-pages` fails while the source is still the legacy Jekyll one:
  `gh api --method PUT repos/janzen01/efcore.pagination/pages -f build_type=workflow`. **Do it before merging
  a change that removes the Jekyll tree from `master:/docs`,** not after — the wrong order rebuilds Jekyll
  against a tree with no site root and takes the frozen URLs down with it.
- **The `github-pages` environment needs a `v*` **tag** deployment policy**, and this is the second piece of
  repository state no file here can set. Publishing moved to `release: published`, where `github.ref` is
  `refs/tags/v10.1.0` — but the environment shipped with two *branch* policies (`master`, `gh-pages`) and
  none for tags, so `deploy` was refused by the environment gate before `deploy-pages` ever ran, whatever the
  workflow said. Added with
  `gh api --method POST repos/janzen01/efcore.pagination/environments/github-pages/deployment-branch-policies -f name='v*' -f type='tag'`.
  Re-check it if the environment is ever recreated: the symptom is a red `deploy` reading
  "Branch v10.1.0 is not allowed to deploy to github-pages", which names a branch for what is a tag. The
  `master` branch policy stays, because a dispatch from `master` is the sanctioned way to redeploy (see below);
  `gh-pages` names a branch that no longer exists and goes.
- **The build lives in [docs-build.yml](.github/workflows/docs-build.yml) and is called twice.** `ci.yml`
  calls it on every pull request (`upload: false`) and `docs.yml` calls it from a published release to produce
  the artifact it deploys (`upload: true`) — one copy, so a PR verifies exactly what gets published. It is part
  of `ci-ok`, which means the verifiers below are a **required** gate: without them a dead link merges
  green and then renders inside a released package forever.
  Two things follow. **Guard the Pages steps on `inputs.upload`, never `github.event_name`** — inside a
  called workflow that expression is the *caller's* event, so `!= 'pull_request'` would fire on a fork PR and
  redden a required check on a Pages API call it should never make. And **`docs.yml` is deploy-only**, so its
  artifact hand-off and environment wiring are not exercised by a merge at all — now that it runs on releases
  rather than pushes, months can pass between real runs. Dispatch it once after changing them.
- **`docs.yml` publishes on `release: published` — of either line, a prerelease included — and always builds the
  newest release in the repository.** The root is the newest release of any line: during a new major's preview
  that is the preview, because the preview is meant to be used and its documentation with it. What keeps that
  honest for everyone else is that **no package points at the root**: each line's READMEs and its
  `<PackageProjectUrl>` name that line's own copy (`/v10.1.x/`, `/v11.0.x/`), and the root carries a banner
  pointing at the stable line while its release is a prerelease (`PreviewBanner.vue`, root locale only). The
  packages from before this (10.0.0–10.1.1 project URLs, the 10.0.x READMEs) are exactly who that banner is for.
  This is a deliberate departure from the usual "root = latest stable, preview under /next": the preview window
  is short and nothing new points at the root.
  **The build ignores the event's ref.** `docs-build.yml` checks out the newest `v*` tag
  (`git -c versionsort.suffix=- tag --sort=-v:refname`; plain version order puts `11.0.0-rc.10` above `11.0.0`)
  before Node and pnpm are set up, and fails unless that tag's `<Version>` matches it. It reports the tag as an
  output, and `deploy` recomputes the newest tag from its own checkout and refuses a mismatch or a missing
  output — a second check that does not trust the first, for the one silent failure left: the two lines'
  copies of `docs-build.yml` drifting apart. A 10.x servicing release
  therefore redeploys the 11.x tree, whose archive picks up the new `v10.1.*` tag by itself (see *Versioned
  copies*) — the root never goes back to an older line. Two consequences. **`docs-build.yml` must stay
  identical on both lines**: a release executes the workflow file at *its own* tag, so 10.x's copy of these
  steps runs against the 11.x tree. And **a dispatch is safe from any branch but never against an old tag** — the
  workflow that runs is the one at the dispatched ref, and a tag from before this logic (`v10.1.1` and older)
  rebuilds itself and puts that release back at the root. Dispatch from `master`; the `github-pages`
  environment allows `master` and tags `v*`. That same dispatch is how the deploy wiring gets exercised after a
  change, since a release is otherwise the only trigger.
  **Every clause of the `if:` on `build` names its own event**, and that is load-bearing rather than tidy:
  written loosely, the old gate was fail-open for any event carrying no release payload, because GitHub casts
  both `null` and `false` to 0. Anything added later is refused until someone thinks about it.
  **Consequences worth knowing.** A documentation-only fix publishes with the next release of either line, or
  with a dispatch from `master` — which builds the newest *tag*, so the fix must already be in a tag. And a
  release that opens a **new** `X.Y` line ships READMEs pointing at a `/v<line>.x/` path; the release's own docs
  deploy publishes it, which is why the `nuget` approval waits for that deploy (*Releasing*).
- **`actions/checkout` in `docs-build.yml` needs `fetch-depth: 0`.** `sync-archive.mjs` reads `docs/src` out of
  each released line's **tag**, and the default shallow checkout has none — the build dies before VitePress
  starts. CI is the only place this is exercised, because a local clone always has its tags.
- **`pnpm/action-setup` is passed `package_json_file: docs/package.json`.** Its default is `package.json`
  resolved against the *repository root*, which has none, and `defaults.run.working-directory` does not apply
  to a `uses:` step's inputs. Remove that input and the job dies before it reaches the build.
- **`pnpm docs:build` is the local build.** It *starts* by running the script tests and then
  `scripts/sync-archive.mjs` (see *Versioned copies* below), and ends by running
  `scripts/verify-frozen-urls.mjs` and then
  `scripts/verify-anchors.mjs`. Keep all five chained: `verify-frozen-urls` is the only thing standing between
  a rename and a dead link inside a released package, and `verify-anchors` catches what `ignoreDeadLinks`
  structurally cannot — a link to a heading that no longer exists on a page that does. It reads ids out of
  `.dist` rather than
  deriving them from the markdown, because **VitePress slugify is not GitHub slugify**: an apostrophe becomes
  a dash (`keep-a-big-table-s-page-count-cheap`) and an em dash survives into the id verbatim
  (`paginateselectmapasync-—-sql-then-finish-in-memory`). Guessing the slug is how the two dead anchors that
  motivated the script got written.
- **The published URLs must keep answering, and every one of them ends with a slash** (`/guide/query-string/`).
  They ship inside the four package READMEs, which nuget.org renders per version forever. This is *not* a
  freeze on the site's structure: a page may move, as long as the old path still publishes something — the
  page, or a **redirect stub** (a markdown file whose `head` sets `http-equiv: refresh`, the same trick the
  MDS Dynamics docs use at their root). Later versions' READMEs can then point at the new location.
  What the rule really guards against is the accident: pages are authored as **`<name>/index.md`** →
  `<name>/index.html`, and renaming one to `<name>.md` builds `<name>.html`, which GitHub Pages serves at
  `/guide/query-string` but **not** at `/guide/query-string/`. `docs/scripts/verify-frozen-urls.mjs` fails the
  build when one of those paths has nothing behind it, stub or page. Its hardcoded list is *history* — what
  `10.0.0` published, never removable — and it additionally **reads the root and package READMEs** and requires
  every site URL they advertise to exist too. Only the **package** READMEs are what the *next* release
  freezes — packaging is per project and the root README ships in no package at all, so its URLs are checked
  and never promoted, and the script's closing summary counts the two sources separately. So repointing
  a README is safe: forget to publish the target and the build says so, naming the README. **A `#fragment` in a
  README URL is checked the same way**, against the ids in the built page — a README deep link is frozen exactly
  like the page it points into, and `verify-anchors.mjs` cannot see it (that one walks the markdown sources;
  these are absolute URLs in files VitePress never builds).
- **A dead link fails the build** (`ignoreDeadLinks: false`). Links are **relative within a section**
  (`../configuration/`, `../query-string/#guards`) and **root-absolute across sections**
  (`/guide/projections/`), always ending in a slash. Both halves matter: a relative link that crosses a
  section boundary resolves inside the *current* one, which is how two guide pages ended up pointing at the
  `/guide/aspnetcore/` redirect stub and silently losing their `#fragment` on the way through.
- **Which section a page belongs to is decided by how it is read**, not by what it is about: the guide is
  prose you follow once (one example per idea, link out for the full list), the reference is looked up
  mid-task and is exhaustive (one subject per page, signature + what it refuses + captured SQL), integrations
  are per package, the cookbook is task-shaped. A corollary that is easy to violate: **every fact has exactly
  one home** and the other pages link to it. A per-method enumeration inside the guide, or a second copy of
  the guards table, is the thing this rule exists to prevent.
- **Navigation lives in `docs/src/navigation.json`**, not in front matter and no longer in `config.mts` — see
  *Navigation is versioned with the pages* below. **Content** pages carry no front matter at all;
  VitePress takes the title from the first `#` heading. The exceptions are structural and each has to be one:
  `docs/src/index.md` is `layout: home` and is front matter almost end to end, and the four redirect stubs
  carry the `head` refresh plus `search: false` / `robots: noindex` described above. A new page has to be added
  to the sidebar by hand, or it is reachable only by link and search.
- **`.gitignore` keeps `docs/*` deny-by-default** and re-includes the project by name (`!docs/src/`,
  `!docs/.vitepress/`, `!docs/scripts/`, `!docs/package.json`, `!docs/.npmrc`, `!docs/pnpm-lock.yaml`).
  `.npmrc` is load-bearing — it holds the `shamefully-hoist=true` without which `pnpm docs:dev` renders a
  blank page — so it is not a stale entry to tidy away. A new directory that is
  not re-included is invisible to git and therefore to the build, which then publishes a site missing that page
  without failing. Everything else under `docs/` is local planning and stays untracked — including
  `docs/archive/`, which is generated and named in the build-output block on purpose, because a directory full
  of pages that is deliberately absent from git otherwise reads as an oversight.
### Versioned copies
The site is versioned by **[@viteplus/versions](https://viteplus.github.io/versions/)**: `defineVersionedConfig`
replaces `defineConfig`, serves `docs/src` at the root, and serves every subfolder of `docs/archive/` at
`/<name>/`. The folder name **is** the URL segment, verbatim.
- **One copy per `X.Y` line, not per release** — `v10.0.x`, `v10.1.x`, later `v11.0.x`. The boundary sits where
  documentation can become *untrue*, and that is the middle component: within a line the third only ever adds
  surface, so a frozen link may name something newer than the reader has but never something that is gone.
  Removing needs a Y bump, which gets its own copy. A copy per release would instead mean a new snapshot and
  ~36 README link edits every single time. **A segment is never dropped from the manifest**: the packages of
  that line name it in their READMEs and in `<PackageProjectUrl>`, and nuget.org renders both for as long as
  the version exists. `verify-frozen-urls.mjs` holds the published ones in its history lists.
- **`docs/archive/` is generated and gitignored — never hand-edited.** `scripts/sync-archive.mjs` rebuilds it
  before every dev server and build, reading `docs/src` out of each line's git tag, and its **manifest is the
  `versions` array at the top of that script**. An older line is named by its tag *prefix* (`line: 'v10.1.'`),
  not by a tag: `newestOf` picks the line's newest stable release, or its newest prerelease while it has no
  stable one, so a servicing release reaches its archived copy with the next deploy and nobody edits the list. Generating rather than committing is the point: a committed
  archive would put a second copy of all 26 pages in the tree per line, and every search across the repository
  would have to learn to skip them. `git grep` finds one copy; ripgrep honors `.gitignore`, so it does too.
- **The script rewrites links, and all three of its guards matter.** An archived page's root-absolute links
  (`](/guide/…`, the home layout's `link:` front matter, the four stubs' `http-equiv: refresh` targets) are
  rewritten to sit behind the version segment. `strays` refuses a root-absolute link to an unknown section and
  `siteAbsolute` refuses the site's own `https://janzen01.github.io/…` URL, both *before* rewriting; `leaked`
  refuses a section path that survived *after* it. The post-condition is the one that bites, because an
  unversioned link **is not a dead link** — it resolves, to the same path in the current version — so neither
  `ignoreDeadLinks` nor `verify-anchors` can see it. Verified by disabling a rewrite rule and watching `leaked`
  fail the build. **Write in-site links root-relative, never as the site's absolute URL**: none of the rewrites
  key off a hostname, so an absolute one is the same leak wearing a different shape — which is why it is
  reported as its own case instead of being left to `leaked`, which could only name a fragment of the hostname.
- **`srcExclude` has exactly one reading, in `scripts/src-exclude.mjs`**, used by `sync-archive.mjs` and
  `verify-anchors.mjs` alike. It was being interpreted three ways — VitePress globs it, and each script had its
  own regex and its own matcher — and every disagreement was a page one tool treated as real and another did
  not. The patterns are rooted at `docs/` and written against `src/…`, so they cannot match
  `archive/<version>/…` on their own: read naively, an excluded draft stays out of the root and is published
  under a frozen version prefix, with a green build. Two behaviors in that module are load-bearing and neither
  is plain picomatch's:
  **a directory pattern excludes what is under it, wildcard or not** (VitePress passes `srcExclude` to
  tinyglobby as `ignore`, where `src/drafts` *and* `src/draft*` each cover `src/drafts/index.md`; picomatch
  alone does neither, and that gap published the pages). Only an already-recursive `**` is left unexpanded —
  keying that off a trailing `*` instead reopened the hole for the wildcard form, and the check that was
  supposed to catch it measured against a fixture with no such directory, so every pattern passed it
  vacuously. And **a config the parser cannot read throws** rather than returning an empty list, because
  failing open here fails in the direction that publishes them. The array is matched **anchored to the start
  of a line**, for the same reason: this file is half prose and its comments quote option values verbatim, so
  an unanchored match read a commented-out `srcExclude: ['cs/**']` as the option. That throw is caught inside `configuredSrcExclude`, which prints
  it and exits: both callers are command-line tools that can only abort, and left to propagate it reached one
  as a clean diagnostic and the other as a raw stack naming a file the reader never ran. `picomatch` is an
  explicit devDependency for this rather than a transitive one borrowed from Vite. The hardcoded `cs/` and
  `public/` skips stay: `public/` is shared site chrome, and `cs/` is a page no pattern covers any more but old
  tags still carry.
- **`scripts/sync-archive.test.mjs` covers the pure halves plus the writer**, run by `pnpm docs:test` and
  chained first in `docs:build`, so `ci-ok` gates them. `docs:test` **names each test file, in a run of its
  own**: `node --test` with a pattern that matches nothing reports zero tests and exits 0, and with two files
  named it skips a missing one just as silently, so a rename would have taken the gate with it. The writer's
  cases (idempotent writes with pruning, the case-only rename, a link that leads nowhere) work in a temp directory
  through the exported `writeArchive`, which is why it is a function of its own and not part of `main()` —
  disabling the prune or the byte comparison used to leave the suite green. Most cases in it had been verified
  once by hand — by editing the config, building, and reverting — which left nothing behind to notice a
  regression; the two `srcExclude` cases above are there because both of those failure modes shipped and were only
  caught by review. The main body of `sync-archive.mjs` is behind an `import.meta.url` guard so the helpers can be
  imported without it.
  **`scripts/verify.test.mjs` covers `verify-frozen-urls.mjs` and `verify-anchors.mjs` from outside**: it starts
  the real script against a small fixture tree, passed as the script's optional docs-root argument, and asserts
  the exit code and the message for each of the script's checks. The frozen-URL fixture is built from that
  script's own output, so the frozen lists have no second copy; the test holds only the length of each, which
  belongs to this release line, so an entry added to a list changes the count in the test as well.
  **`scripts/version-switcher.test.mjs`** is the third file of `docs:test`; see the `VersionSwitcher` item below.
- **The working-tree leg reads only tracked files.** Every pinned line comes out of git; the newest one is read
  off disk, because it is the content being edited — but filtered through `git ls-files`, so an untracked draft
  under `docs/src` cannot be archived. Without that filter a local build published a page CI does not have, and
  `verify-frozen-urls.mjs` then reported a package README URL as satisfied from it — and that URL is what the
  next release freezes on nuget.org permanently. Filtering the walk rather than reading the index directly
  keeps a locally deleted file simply absent instead of throwing.
- **Reading a tagged line costs one `git ls-tree -z` and one `git cat-file --batch`**, not a `git show` per
  file. `-z` also stops git quoting a path it considers unusual, which the per-file form would have sliced
  apart as a name. Measured: a full run went from ~790ms to ~170ms, which matters because the dev server runs
  this on every save — and cheap enough that the watcher just runs the whole thing rather than carrying a flag
  to skip the tagged lines.
  `parseBatchStream` locates each blob by the **length in its header**, never by scanning, because a page may
  contain a line shaped like one. It also **refuses a non-`blob` answer**: git reports an object it cannot
  produce as `<sha> missing`, which has no size, so reading naively archives that page empty and leaves every
  later one unaligned. A partial clone — `actions/checkout` takes a `filter` input — is how that happens.
- **Writes are idempotent and anything unwritten is pruned.** A file is touched only when its bytes change, and
  whatever the run did not produce is deleted, so a renamed page cannot linger in an archived copy. **The run
  collects every file first, then prunes by exact name, and writes last**: NTFS and APFS keep the existing spelling
  of a name through `mkdirSync({ recursive: true })`, so after a case-only rename in `docs/src` a page written before
  the prune lands under the old spelling, where the prune deletes it or, if it ignores case, `vitepress build` reports
  a dead link to the new one. CI runs the script tests on Ubuntu, where a case-only rename cannot go wrong, so it is a
  local `docs:build` on Windows or macOS that guards the order. Rename such a page in two steps, `git mv faq tmp` and
  `git mv tmp FAQ`: the working-tree leg keeps only the spelling git tracks, so after a plain `mv` on such a disk the
  page is missing from the archive while `git status` shows nothing, and `git mv` refuses to rename a directory
  straight to its own name in another case. Idempotent writes are what lets the dev server re-run the script on every
  edit — measured: no source change rewrites nothing, one edited page rewrites exactly one archived file — and they
  keep a `docs:build` in one terminal from yanking the archive out from under a `docs:dev` in another.
- **The dev server re-syncs the newest line on every edit**, through the `janzen-sync-archive` Vite plugin in
  `config.mts` (`apply: 'serve'`). Without it the script's single run before `vitepress dev` left `/v<line>.x/`
  serving a start-up snapshot while the root followed edits — and that versioned page is exactly what an author
  opens to check the rewriting, so the stale render reads as "my change did not take effect". Three details are
  each load-bearing. It watches **`docs/src` only**, compared with the separator appended — the script writes
  into `docs/archive`, which VitePress also watches now that `docs/` is the source root, and `resolve` drops a
  trailing slash, so without the separator a sibling like `docs/src-notes/` matches too. It runs **one sync at
  a time** with a single catch-up, because two overlapping runs each prune whatever their own run did not
  produce, and the earlier one then deletes a page the later one has just written with nothing scheduled to put
  it back. And it **clears that flag on `close`**, so a sync still in flight when the server stops cannot
  schedule one more against a server that is gone — a save usually precedes Ctrl+C, so that is the common case
  rather than the rare one.
- **A manifest entry whose ref carries no `docs/src` is refused with its own message.** `git ls-tree` exits 0
  with empty output for a path a ref simply does not have, so it is not an error the surrounding `catch` can
  see; unguarded it surfaced as a raw ENOENT stack from the summary walk. `v10.0.0` is a real instance — it
  predates this site — and the release checklist invites adding older lines.
- **`verify-anchors.mjs` walks the archive too**, with each root carrying its URL prefix. That catches a broken
  fragment or a link into a stub inside an archived page. It does **not** catch version leakage — that is what
  `leaked` above is for, and a test that assumed otherwise passed while the leak was live.
- **`srcDir` must stay absent from `config.mts`.** The plugin reads it as the root *containing* `sources` and
  `archive`, so the old `srcDir: './src'` sent it looking for `docs/src/src` and threw at startup. Two things
  follow from docs/ being the source root instead. **`srcExclude` is rooted there and every entry earns its
  place** — `['*.md', '.dist', '.vitepress/cache']`. `*.md` keeps out the gitignored planning notes at
  `docs/*.md`, which would otherwise build locally and not in CI. The other two are the build output and the
  dep cache, which the move pulled inside the source root and which nothing else covers: VitePress's own
  default ignores `**/node_modules/**` and `**/dist/**`, and this `outDir` is `.dist`. Neither holds markdown
  today, but one `.md` left in `src/public/` is copied into `.dist` by a build and becomes a page at the site
  root on the next one, archived under every version with it. And **`vite.publicDir` must name `src/public`** —
  VitePress resolves the public directory as `resolve(srcDir, vite.publicDir || 'public')`, so dropping
  `srcDir` silently stopped publishing the favicon and the logo.
- **Never pass a flag to `vitepress dev` / `vitepress build` here.** The plugin computes its root as
  `join(cwd, process.argv[3] ?? '', srcDir ?? '')` — `argv[3]` is meant to be the docs directory in upstream's
  `vitepress dev docs`, and we run from inside `docs/` with no path, so it is normally undefined. Add anything
  and it is read as a directory: `pnpm docs:dev --port 5199` dies with
  `Source directory …\docs\--port\src does not exist`. Change the port (or anything else) through
  `.vitepress/config.mts`, never on the command line.
- **There are no `locales` at all, and that is deliberate.** The plugin gives every archived version its own
  locale entry with `label: ' '`, and VitePress renders a language switcher for any site with more than one
  labeled locale — so a `locales` block reintroduces a translations menu listing blank entries. With no
  locales configured the plugin leaves those entries unlabeled and VitePress renders nothing. `nav`, `sidebar`
  and `outline` therefore live in the **top-level** `themeConfig`, which is exactly the shape the plugin expects
  when there are no locales; `lang` is top-level too. Verified in the built DOM, in both directions.
- **Navigation is versioned with the pages.** `docs/src/navigation.json` holds `nav` and `sidebar`, and
  `sync-archive.mjs` copies it into each archived line **verbatim**, like every non-markdown file, so each
  version is rendered with the navigation it was written against — a page the newest line adds, renames or
  drops no longer appears in, or vanishes from, every older copy. `scripts/navigation.mjs` keys the copies the
  way the plugin reads them, and three details in it are load-bearing. The links stay **as authored**: the
  plugin prefixes internal links with the version itself (a `base` on each sidebar group, which VitePress
  concatenates onto each child link; a joined path on each nav link) and leaves `http…` links and anything
  flagged `skipVersioning` alone, so a rewrite would publish `/v10.1.x/v10.1.x/…`. A nav is keyed by the
  **bare** segment (`'v10.1.x'`) — `'/v10.1.x/'` silently falls back to the root nav. And every nav carries
  its own `VersionSwitcher`, because the plugin only injects the version list into a component it finds in
  that locale's nav. A tag without the file (`v10.1.1` and older) gets the root navigation, which is what it
  was built with. Verified by editing one archived copy's label and building: only that version showed it.
  The root file is imported by `config.mts`, so editing it restarts the dev server. Check `.dist` for `//`
  in an href after touching it.
- **Every version indexes itself, and `search` carries no options at all.** The plugin gives each archived
  version its own locale and VitePress builds one index per locale, so a search on `/v10.0.x/` only ever sees
  `/v10.0.x/` and the root index holds no archived page — the duplicate-hits-across-versions problem cannot
  arise, and the `_render` that used to blank `archive/` was guarding against it. What that actually did was
  leave every archived page with a search box over an empty index (`documentCount: 0`), the copy every package
  README points a reader at included. Measured after removing it: root 210 documents, `v10.0.x` 196,
  `v10.1.x` 210, and zero archived paths in the root index. The **sitemap** drops only the newest line's archived copy, for the matching reason: it is byte-identical to
  the root, and submitting both asks a crawler to pick a canonical between two copies of one page. Every other
  version is different content and is submitted — with a preview at the root, `/v10.1.x/` is where the stable
  documentation lives. Redirect stubs are dropped in every version.
- **`editLink` is switched off for archived versions** by a post-processing loop at the bottom of `config.mts`,
  next to the mermaid `optimizeDeps` fix. Inherited, it would offer to edit the file living at that path on
  `master` today — different content, from a line the reader deliberately is not reading.
- **The `VersionSwitcher` component is used rather than the built-in dropdown**, registered in
  `.vitepress/theme/index.ts` and placed in the nav as `{ component: 'VersionSwitcher' }` with
  `versionSwitcher: false` to suppress the built-in one. It keeps the reader on the page they were reading,
  which is the whole point when the link that brought them came out of a package README and named a page.
  **It lives in `.vitepress/theme/components/VersionSwitcher.vue` — our copy of the packaged component**,
  because neither the ordering nor the labels are configurable upstream: the menu is built straight off the
  `versions` Set, whose order is whatever `readdirSync` returned (alphabetical, so oldest first), and each
  entry's text *is* its path segment, so a label cannot be smuggled in without breaking the link. Three
  behaviors are ours and all should survive a version bump of the package. **Newest first**, sorted on the
  `X.Y` in `v<major>.<minor>.x` rather than as a string, so `v10.9.x` does not fall below `v10.10.x` the
  first time a line reaches double digits. And **`latest` is a label, not a destination**: upstream offered
  the current version as its own entry named after `versionsConfig.current`, so the menu read `latest`,
  `v10.0.x`, `v10.1.x` — three items for two lines, with nothing saying the first two are the same pages.
  The newest line's archived copy is byte-identical to the root while it is current, so the two collapse into
  one entry, `v10.1.x (Latest)`, **linking to the root**: that is what the sitemap advertises and what every
  page's canonical names, so the switcher must not send readers to the duplicate instead. The consequence to
  expect is that on `/v<newest>.x/` itself no entry is marked active, because the entry points at the root —
  the button still reads the active label. And **no link leaves the site**: on a page that does not exist
  `relativePath` is whatever the address bar holds, so `page-segments.mjs` beside the component passes on only a path
  made of plain segments and sends every other one to the version's home page. It is an allowlist because removing
  the segments that look wrong did not hold: VitePress rewrites the link once more after the component built it.
  **It renders only after mount, and that is load-bearing.** Everything it computes reads router and site
  state -- `relativePath`, `localeIndex`, and the `versions` Set the plugin injects as a nav-item prop --
  which do not line up between the server render and the client's first render. Vue bailed out of hydrating
  the nav and re-created the tree from there down, leaving the server's copy of everything after the nav bar
  **orphaned in the DOM**: a second sidebar, a second content column and a second footer, on every page of
  every version, with `Hydration completed but contains mismatches` in the console. Matching the server
  (rendering nothing) until `onMounted` makes the first client render agree, hydration completes, and the
  switcher appears a tick later -- invisible for a nav control. Measured before and after with
  `--dump-dom`: `class="VPContent"` twice per page, once after.
  Two traps when re-testing this. The duplication is **site-wide**, so a page with no diagram and no badge
  still shows it -- do not conclude from one page that the content is at fault. And it is invisible to
  `docs:build`; only the rendered DOM shows it.
  One known wart, inherited and left as-is: targets are built from `relativePath`, so links read
  `/reference/query-string/index` rather than `/reference/query-string/` — served correctly by GitHub Pages
  (measured: that form, the trailing-slash form and `/index.html` all answer 200), but not the canonical
  form, which is why `transformPageData` emits a canonical at all.
- **Every content page carries a `<link rel="canonical">`, emitted by `transformPageData` in `config.mts`.**
  That is what the wart above makes necessary: the switcher links the `/index` form from every page of every
  version, so without it each page is crawlable at two addresses while the sitemap advertises one. One tag in
  the built file covers all of that file's addresses. **Archived pages point at themselves**, not at the root —
  they are a different version's content, and saying otherwise becomes a lie the moment their line stops being
  the newest. The four redirect stubs are **skipped**: they already say "do not index" three ways, and pairing
  `noindex` with a canonical sends a crawler contradictory instructions. The published origin is `SITE` in
  `scripts/site.mjs`, which also produces `base`, the favicon prefix, `sitemap.hostname` and the address the
  scripts look for — the canonical is the one nothing checks, so a rename that missed it would leave
  every page naming an address that no longer exists while the sitemap correctly advertised the new one.
- **`scripts/site.mjs` holds what `config.mts` and the scripts have to agree on**: that origin, the list of
  archived versions, every page with the address it is served at, which pages are redirect stubs (read from their
  front matter, so a new stub needs no list), the ids of a built page, and `failOn`, which reports **every** problem
  before the run ends. Use it rather than reading any of these a second time.
- **A new file under `.vitepress/theme/` needs the dev server restarted.** HMR picks up edits to a theme that
  already existed, but not the theme appearing for the first time, and the symptom is that the stylesheet
  simply has no effect while the build output has it. Cost an evening once: the mermaid CSS below looked
  broken when it was only unloaded.
- **Client-rendered output cannot be checked with `curl`** — in dev VitePress serves a 552-byte shell and
  mounts everything in the browser, and mermaid draws its SVG there too. To see the real DOM without asking
  someone to look: `& "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" --headless=new
  --virtual-time-budget=8000 --dump-dom <url>`.
- **The reading-preferences menu is `@nolebase/vitepress-plugin-enhanced-readabilities`**, mounted into the
  `nav-bar-content-after` and `nav-screen-content-after` slots in `.vitepress/theme/index.ts` (Layout Switch,
  which widens the content for the wide SQL blocks and tables, plus Spotlight). It needs **both** halves of
  the `vite` block in `config.mts`: it ships raw `.vue` in its dist, so `optimizeDeps.exclude` keeps the dev
  server from pre-bundling it (otherwise the menu silently never mounts) and `ssr.noExternal` makes Vite
  bundle it for SSR instead of letting Node `require` a `.vue` file (otherwise the production build fails
  while rendering). Same pairing as the MDS Dynamics docs. Extending the theme this way does not disturb
  mermaid, which registers through a Vite alias rather than through the theme — verified in the rendered DOM,
  not assumed.
- Mermaid comes from `vitepress-plugin-mermaid` via `withMermaid()`. It declares a peer on VitePress 1.x and we
  run the 2.0 alpha, so pnpm prints an unmet-peer warning; the diagrams render regardless (same pairing as the
  MDS Dynamics docs). If they ever stop rendering, that warning is the first place to look.
- **`withMermaid()` reads two separate keys and they are not interchangeable.** `mermaid` is the runtime
  config handed to `mermaid.initialize()`; `mermaidPlugin` is the markdown rule's own options. Setting
  `class` under the first does nothing at all -- the rule only ever reads `mermaidPlugin.class`.
- **The diagrams are `mermaid-diagram`, not `mermaid`, and that rename is a second line of defense rather
  than the fix it was first taken for.** The symptom was that **every page carrying a diagram rendered the
  diagram and then "Syntax error in text" underneath it**. The sources were never wrong -- all six parse
  cleanly, and the correct rendering beside the error proves it: mermaid's own sweep had found a stray,
  empty `.mermaid` div and replaced it with its error graphic. `startOnLoad: false` does **not** close that;
  it was tried and the sweep still ran. Renaming does, because the component renders explicitly by id and
  never needs to be found by a selector.
  **Where that stray div came from was diagnosed wrongly at first**, and the wrong answer is recorded here
  because it is the one a reader will reach for again: it looked like the mermaid component's own
  `<Suspense>` failing to hydrate. It was not. The whole page was being duplicated -- see the
  VersionSwitcher note above -- and the second `.mermaid` div was one symptom among a second sidebar, a
  second content column and a second footer. Fixing the switcher removes the stray div at the source. The
  rename stays anyway: it costs nothing and it keeps mermaid's global sweep off anything it did not create.
  Two consequences. `.vitepress/theme/mermaid.css` is written against `.mermaid-diagram`, so the two must be
  renamed together. And the symptom is invisible to every check in `docs:build` -- it appears only in a
  browser, so it is what the rendered-DOM check exists for.
- **`optimizeDeps.include` is post-processed at the bottom of `config.mts`, and both edits are about that
  plugin's age.** It hardcodes mermaid's *dependencies* by name, from 2024, so the list drifts in both
  directions as mermaid moves. `debug` is dropped because mermaid 11 no longer has it and Vite logged an
  unactionable "Failed to resolve dependency" on every dev start. **`mermaid` itself is added**, and that one is
  not cosmetic: the plugin never names the package it is a plugin for, and Vite does not crawl inside
  `node_modules` for imports, so mermaid was served to the browser raw — and with it its CommonJS
  dependencies, where `import fastdom from 'fastdom'` throws and **`pnpm docs:dev` renders a completely blank
  page**. Pre-bundling mermaid pulls the whole subtree into one ES module and fixes the class, not the
  instance; adding the individual leaf dependency instead does not work, because mermaid stays raw and the next
  CommonJS dependency down fails the same way.
  Two things make this easy to lose an evening to. The production build is **unaffected** — it bundles
  properly, so `pnpm docs:build` is green either way and CI can never catch it. And the dep cache is **not** at
  `node_modules/.vite`: VitePress points `cacheDir` at `.vitepress/cache`, so that is what to delete when
  forcing re-optimization, and `.vitepress/cache/deps/` is where to look to see what actually got pre-bundled.

## graphify — read the graph before the source
The knowledge graph at `graphify-out/` (god nodes, communities, cross-file edges) is **not committed** — it is
reproducible from source (AST + local clustering, no API cost). **Generate it yourself first**: run `graphify update .`
once after cloning; the git hooks then keep it current. Hooks enforce graphify-first; follow it:
- **No `graphify-out/` yet?** (fresh clone) → run `graphify update .` before relying on graph queries.
- Codebase questions → `graphify query "<question>"` first (scoped subgraph, far smaller than grep). Use
  `graphify path "<A>" "<B>"` for relationships, `graphify explain "<concept>"` for one concept.
- Read raw source only after graphify orients you, or to edit/debug specific lines.
- **After changing code** → `graphify update .` (AST-only, no API cost) to keep the graph current.
- `/graphify` → invoke the `graphify` skill.

## Commands
| Action             | Command                                                       |
|--------------------|---------------------------------------------------------------|
| Restore            | `dotnet restore Janzen.Pagination.slnx`                       |
| Build              | `dotnet build Janzen.Pagination.slnx -c Release -warnaserror` |
| Test               | `dotnet test Janzen.Pagination.slnx -c Release`               |
| Test the docs scripts | `pnpm docs:test` (in `docs/`; `docs:build` runs it first)  |
| Pack               | `dotnet pack Janzen.Pagination.slnx -c Release -o ./artifacts` |
| Refresh code graph | `graphify update .`                                           |

- The build entry point is the **`.slnx`** solution (`Janzen.Pagination.slnx`) — four packable library projects plus
  `test/Janzen.Pagination.Tests` (`IsPackable=false`, so it is excluded from packing *and* from the public-API
  analyzers).
- `TreatWarningsAsErrors=true` — warnings fail the build, with **no exceptions** for the packable projects. Missing XML
  docs (`CS1591`) included: a new public member without a doc comment is a build error. Only
  `test/Janzen.Pagination.Tests` suppresses `CS1591`, scoped in its own `.csproj` — that assembly has no consumers.

## Architecture
```
src/
  Janzen.Pagination.EntityFrameworkCore/   core engine — PaginateConfig<T>, query building, PaginateAsync
  Janzen.Pagination.PostgreSql/            native ILIKE provider (NpgsqlLikeStrategy)
  Janzen.Pagination.AspNetCore/            query-string binding, ProblemDetails, links, OpenAPI metadata
  Janzen.Pagination.NodaTime/              Instant / LocalDate filter · sort · project
```
`EntityFrameworkCore` is the core engine; `PostgreSql`, `AspNetCore`, and `NodaTime` build **on top of it** and are
independent of each other — consumers pick the extensions they need:
```
        Janzen.Pagination.EntityFrameworkCore   (core engine)
                          ▲
         ┌────────────────┼────────────────┐
    .PostgreSql       .AspNetCore       .NodaTime
  (ILIKE provider)   (web pipeline)   (NodaTime types)
```

## Public API surface
- **`PaginateConfig<T>`** — fluent, per-entity contract (`PaginateConfig<T>.Create(b => …)`): `.WithLimits(default, max)`,
  `.WithGuards(…)`, `.WithContainsLimit(…)`, `.WithMinSearchLength(n)`, `.WithMaxOffset(n)`, `.AllowUnlimited(maxRows)`, `.Sortable(name, expr)`, `.DefaultSortBy(…)`, `.WithTieBreaker(expr)` (unique key appended as the
  final order → deterministic paging), `.Searchable(name, expr)`, `.IgnoreSearchByInQueryParam()`,
  `.Filterable(name, expr, ops…)`, `.FilterableMany(name, coll, expr, ops…)` (matches any element → `Any(...)`), plus
  `.ShowBadge(name, cssClass?)` / `.When(bool)` on the field declared immediately before. Often exposed via an
  `IPaginateConfigProvider<T>`.
  **`PaginateConfigDefaults`** is the shared-limits object: passed to `Create(defaults, b => …)`, or assigned once
  to the static `PaginateConfigDefaults.Shared`. Resolution is `WithX` > the passed object > `Shared` > the engine
  constant, read at `Build()` time — so a shared value is a default, never a ceiling a config cannot raise, and a
  config never observes a later assignment. `AllowUnlimited` is deliberately **not** on it: an unbounded read is a
  claim about one resource's size. Its arrival is why `WithGuards`' four parameters became `int?` — with the old
  `int` defaults, naming one guard silently reset the other three to the constants, discarding shared values the
  caller never mentioned. Source-compatible and binary-breaking, it shipped in `10.1.0` as the only
  **signature** entry among twelve `CompatibilitySuppressions.xml` entries against the `10.0.3` baseline — the
  other eleven were `CP0014`s the attribute rule surfaced. Moving the baseline to `10.1.0` retired all twelve. The
  11.x packages carry no entry; anything that appears there is a new break, recorded the same way.
  Both `Filterable` overloads have an **operator-less sibling** (`.Filterable(name, expr)`) whitelisting
  `PaginateFilterOperators.For<TValue>()` — the public derivation, and the single place a later release widens a
  row (which then widens every shorthand field on rebuild: release-note it). Ranges are deliberately withheld
  from `string` / `Guid` / `char` / enum, `Null` joins only where the value can be null, and an underivable type
  throws at `Build()` rather than guessing. The empty-array error stays on the *explicit* signature: "derive" is
  a signature the caller picks, never a fallback for a list that came out empty. Note the overload resolution —
  a pre-existing zero-operator call binds to the new overload in normal form and now *configures* instead of
  throwing; only already-compiled consumers keep the old behavior, until they rebuild.
- **`PaginateQuery`** — immutable request: `Page`, `Limit`, `SortBy` (`["field:DESC"]`), `Search`, `SearchBy`, `Filters`
  (`field → ["$op:value"]`), plus `.WithPage(n)` — the same request on another page, which is how a caller with no
  `PaginateLinkContext` (so a `null` `Links`) navigates off `Meta`. It is a `class`, not a `record`: value equality over
  the collection properties would compare by reference and lie, so there is no `with`. In ASP.NET Core it binds from
  `?page=&limit=&sortBy=&search=&filter.<field>=$op:value`.
- **`PaginatedResponse<T>`** — envelope: `Items`, `Meta` (totalItems / itemCount / itemsPerPage / totalPages /
  currentPage, plus the non-positional **`SortBy` / `Search` / `SearchBy` / `Filter` / `HasPreviousPage` /
  `HasNextPage`** — the *effective* request echoed back, so a client sees where `DefaultSortBy` and the
  searchable-field defaults landed; the tie-breaker is deliberately absent from `SortBy`, and field names are
  canonical rather than as-typed), `Links` (first / previous / next / last / **current**), which is `null` as a whole unless a
  `PaginateLinkContext` was supplied; within it, `previous` / `next` are `null` at the edges, while `current`
  never is — it echoes the requested page, past the end included. **Nulls are serialized, never dropped** —
  `"next": null` is the client's answer to "is there a next page", so no `JsonIgnore` on these; the payload
  shape is identical on every page. `current` is a non-positional init-only member, which is what keeps the
  ctor / `Deconstruct` / `with` shape (and the binary contract) untouched — the pattern for extending these
  records additively.
  **`PaginatedMeta` and `PaginatedResponse<T>` hand-write `Equals`/`GetHashCode`**, because a record's
  synthesized equality runs every field through `EqualityComparer<T>.Default` — reference equality for the
  three collection members and for `Items`, which made two envelopes describing the same page unequal. Two
  consequences when touching them: **a new member has to be added to both methods by hand** (the compiler will
  not warn), and the two rules the implementation rests on must survive — `Filter` keys are matched
  **ordinally**, not through either dictionary's own comparer (the binder's is `OrdinalIgnoreCase`,
  `PaginateQuery.EmptyFilters` is `Ordinal`, and deferring to one of them makes equality *asymmetric*), and
  `FilterHash` combines entries **commutatively**, because a dictionary has no order.
- **Entry points** (extension methods on `IQueryable<TEntity>`). One name per projection strategy — deliberately *not*
  overloads, so the choice is explicit at the call site and adding an optional parameter later stays non-breaking
  (`Select` = projected in SQL, `Map` = mapped in memory):
  - `PaginateAsync<TEntity, TResult>(request, config, …)` — SQL-side projection built automatically by reflection.
  - `PaginateSelectAsync<TEntity, TResult>(request, config, selector, …)` — SQL-side projection from a caller-supplied
    translatable `selector` (supports aggregates, sub-collection projections).
  - `PaginateSelectMapAsync<TEntity, TProjection, TResult>(request, config, selector, postMap, …)` — SQL-side
    projection, then `postMap` over the page **in memory** for the fields EF cannot translate.
  - `PaginateMapAsync<TEntity, TResult>(request, config, projector, …)` — paginate, then map **in memory** (computed
    fields / collections needing client-side logic); materializes the full entity.
- **Composers** (same `extension<TEntity>(IQueryable<TEntity>)` block) — build the query and stop before executing.
  Both return `PaginateComposedQuery<TEntity>`: the composed `Query` plus the effective `Page` / `Limit` /
  `SortBy` / `Search` / `SearchBy` / `Filter`, the same values `PaginatedMeta` carries, from the same resolution.
  - `ApplyPaginateFilters(request, config)` — filters + search only (`Query` is the **match set**, unordered and
    unpaged), for facets / sums / exports. Resolves and validates everything, `sortBy` included: it reports the
    ordering that *would* apply without applying it.
  - `ApplyPagination(request, config)` — the full page query. Same validation; **no** count and **no**
    past-the-end short-circuit, so it describes what would run rather than optimizing it away.
  - **`SortBy` went back to non-nullable in `10.1.0`, and that is F16's doing.** It was nullable because the
    filtered composer skipped sort resolution — `ResolveSorts` could *refuse* a config with nothing to order
    by, which would have rejected a facet count over a request that never wanted an order. Making the
    tie-breaker required at `Build()` deleted that refusal, so both composers now validate identically and
    `[]` unambiguously means "resolved, nothing requested". Don't re-introduce the null.
  - Both composers now also call `ResolveSorts`; only `ApplyPagination` applies the result.
  - All three paths (both composers and `PaginateCoreAsync`) go through one private `Compose`, which is what makes
    "the composed SQL is the executed SQL" true — do not give a composer its own copy of a stage. Read the
    assertion behind that claim precisely before quoting it anywhere: `ComposerTests` compares the composed
    query against the command `PaginateMapAsync` executes, **modulo whitespace**, for one request shape.
    `PaginateMapAsync` is the one entry point that adds no SQL-side projection, which is exactly why it is
    the one the comparison can be made against; the other three replace the `SELECT` list, so their executed
    statement is by construction not what `ApplyPagination(...).Query.ToQueryString()` prints.
- **`PaginateFilterOperator`** — `Eq`, `In`, `Null`, `StartsWith`, `Contains`, `ILike`, `GreaterThan(OrEqual)`,
  `LessThan(OrEqual)`, `Between`. Each field whitelists its allowed operators.
- **DI:** `services.AddPagination(b => { b.AddAspNetCore(); b.UsePostgreSql(); b.UseNodaTime(); });` — add only the
  extensions in play. `AddAspNetCore()` wires query-string binding, the `ProblemDetails` exception filter, and OpenAPI
  metadata.

## Providers — LIKE vs ILIKE
- Default search / `Contains` / `StartsWith` emit **portable `LIKE`**, and its case behavior is the engine's,
  **not the column collation's**. That shorthand was wrong in the one direction that matters here: a
  deterministic PostgreSQL collation never case-folds `LIKE` and, before 18, a nondeterministic one is
  rejected by it, so the portable path is case-**sensitive** on PostgreSQL whatever collation is configured
  (measured on 15.19: `$ilike:widget` matched neither `Widget` nor `WIDGET`). SQL Server folds by collation,
  SQLite folds ASCII only, and the plain-`IQueryable` leg is `OrdinalIgnoreCase` for the pattern operators
  while `$eq` / `$in` stay ordinal. The single home for the per-leg table is
  `docs/src/reference/query-string/` under `$ilike`; don't restate it elsewhere.
- `.UsePostgreSql()` registers `NpgsqlLikeStrategy` (`src/Janzen.Pagination.PostgreSql/Like/NpgsqlLikeStrategy.cs`)
  **globally**, upgrading those to native **`ILIKE`** (true case-insensitive). The provider-agnostic `PaginateConfig` is
  unchanged — only the emitted SQL differs. The strategy resolves `NpgsqlDbFunctionsExtensions.ILike` through a
  `MethodInfo` lookup, which is what `Expression.Call` needs — **not** a way of avoiding a dependency. The
  project carries a `PackageReference` to the Npgsql provider and the packed nuspec declares it, so that
  coupling is paid in full either way.
- **A per-resource override exists**: `WithLikeStrategy(...)` on a config wins over the process-wide default
  and is resolved per query, which is what makes one process talking to two providers workable.

## Conventions
- **net11.0-only**, `Nullable=enable`, `ImplicitUsings=enable` ([Directory.Build.props](Directory.Build.props)),
  **C# `15.0` pinned there**, never `latest`: under the RC SDK the IDE reads `latest` as C# 14.
- **CPM** — every package version lives in [Directory.Packages.props](Directory.Packages.props); don't pin versions in a `.csproj`.
  The EF Core family (`Microsoft.EntityFrameworkCore`, `.Relational`, `.InMemory`, `.Sqlite`) is a **range capped below the next
  major** (`[11.0.0, 12.0.0)` on this line, `[10.0.14, 11.0.0)` on `release/10.x`), the way
  Npgsql caps its own: a line's engine loaded against the next EF Core major can fail at runtime, and with the cap
  a restore that resolves EF Core `12.0.0` or later reports NU1608. While a line is in preview its floor sits on
  the release candidate, until the line's first stable release (*Releasing*, step 3).
  **It does not cover the next major's prereleases**, and that is known rather than overlooked: NuGet orders
  `12.0.0-rc.N` below `12.0.0`, so a project on the next major's release candidates resolves this line without a
  word. Measured on the 10.x line, where a net11.0 project on the EF Core 11 release candidates resolved
  `[10.0.12, 11.0.0)` silently. The bound that would cover them, `12.0.0-0`, is itself a prerelease, and a
  stable package with one fails `pack` with NU5104; a stable stand-in such as `11.999.999]` was measured to work
  (as `10.999.999]`) and turned down as not worth its oddity. So the cap protects from the next major's GA on.
  Dependabot writes a bare version back when it bumps a range, so `api-tracking` fails a PR that drops the cap —
  restore the range in that PR rather than relaxing the check.
- **The tree is LF, pinned by [.gitattributes](.gitattributes)** (`* text=auto eol=lf`; `.bat`/`.cmd` carved out).
  Not cosmetic here: the parameter descriptions this library generates land in a *consumer's* committed OpenAPI
  artifact, and the transformer builds them from raw string literals, which the compiler copies **verbatim** —
  a CRLF checkout ships a package whose documentation is CRLF, and the consumer's artifact then rewrites itself
  on every build. The joins in `PaginatedQueryOperationTransformer` are pinned to `'\n'` for the same reason:
  **don't put `Environment.NewLine` back.** `OpenApiTests.No_description_carries_a_platform_line_ending` guards
  both paths at once, and needs the documented config to keep **two** sortable fields and **two** operators on
  `filter.status` — a one-element `string.Join` emits no separator and the test would pass without testing.
- **Prose is American English** — code comments, XML docs, the docs site, the READMEs, commit messages:
  `-ize`/`-ization`, `-or`, `allowlist`, `handwritten`, `catalog`, `canceled`, `artifact`, `defense`, `toward`;
  the Oxford comma in a list of three or more; a comma after `e.g.`. **Literals keep their spelling** — GitHub
  Actions' `cancelled` status and `cancelled()` function, a runtime exception message, an identifier (an
  issue-form field `id` included). When a grammar fix to a comma would change what a sentence says, rephrase the
  sentence rather than keeping or dropping the comma.
- **One layout for the C#**, whitespace and line breaks only:
  - A block or method body of up to five lines sits directly between its braces; a longer one gets a blank line
    after `{` and before `}`. An object initializer is not a body, even after `=> new() {`.
  - A single-statement `if`/`for`/`foreach`/`while` goes on one line without braces, unless the line gets long
    (~150 columns) or the statement is itself a control statement, so nothing nests brace-less.
  - There is **no line-length limit for code** — the ~139 columns below are for a one-line `<summary>` only.
    Content that fits on one line stays on one line however long: a single-argument call, an expression-bodied
    member, a declaration.
  - Anything opened at the end of a line — `(`, `[`, `{`, a raw string — whose content spans lines **closes on a
    line of its own, at the indentation of the line that opened it**. A split argument list puts one argument per
    line. A raw string's content moves with its closing `"""`, because that delimiter decides how much
    indentation the compiler strips: move only the delimiter and the rest lands inside the string. A chain that
    continues after such a closer stays on it (`).WithPagination<T>();`); the next step of a fluent chain keeps
    its own line.
  - A trailing comment stays with the code it describes, not with a closer moved below it.
  - The `csharp` samples in `docs/src` and the READMEs follow the same rules at four-space indentation, with one
    exception for the reader: **no line is joined past 100 columns**, because a sample is read in a fixed-width
    column. A call that would pass it stays split, one argument per line.
- **IDE inspections are taken one by one, not wholesale** — the analyzer's own settings contradict each other in
  places (it flags the same `this.` as both redundant and missing). Taken: redundant `this.` (private fields are
  `_camelCase`, so nothing is left to disambiguate), a guard that throws before a single return as a conditional
  with a throw arm, inverted `if` to reduce nesting, local functions below the code that calls them, `_ =` for a
  discarded probe result, unused usings, redundant `!`, trailing commas, redundant type specifications, and an
  argument-only `[with(...)]` as a constructor call.
  **Left, and not to be "fixed":** loop-to-LINQ on a per-request path (`PaginateHttpRequestExtensions` says why
  its loop is indexed); a collection expression whose result reaches a consumer as `IReadOnlyList<T>`, which
  swaps the `List<T>` or array the caller gets today for a compiler-synthesized type; "redundant" parentheses
  that group mixed operators; `ParseParsable`'s `parsed is not null`, which the nullability annotations call
  redundant and its comment explains; `this.` inside `WithPage`'s initializer, where dropping it reads as
  `Limit = Limit`; a "redundant" cast that decides a boxed type; namespace-vs-folder and naming findings on the
  public API; the property named as `paramName` in `PaginateLinkContext`; and the analyzer's AOT "errors", where
  the build under `-warnaserror` is the authority.
- **XML docs on every public member** — enforced by the build (`CS1591` is *not* suppressed for the packable
  projects). `GenerateDocumentationFile=true`, so the generated `.xml` ships inside the package and drives consumer
  IntelliSense: a wrong summary is worse than a missing one, because it cannot be recalled for that version.
  House style, sampled from the existing members: tabs + LF; single-line `<summary>` up to ~139 rendered columns,
  otherwise `///` + **five** spaces on the body lines. Tags in use: `<summary>`, `<remarks>`, `<param>`,
  `<typeparam>`, `<c>`, `<see cref>`, `<see langword>`, `<paramref>`, `<typeparamref>`, `<b>`, `<inheritdoc />`.
  **Do not** introduce `<returns>`, `<exception>`, `<example>`, or `<seealso>`.
- **`<param>` is all-or-nothing per member** — document *every* parameter or none, because partial coverage raises
  CS1573 (and partial type-parameter coverage CS1712), which is an error here. **An optional parameter is not
  exempt** (verified: omitting `Badge = null` fails the build). Ordinary methods normally name their parameters
  with `<paramref>` inside the summary and carry no `<param>`; where a parameter earns its own description one
  is permitted, provided **every** parameter of that member gets one — `Create`, `PaginateFilterOperators.For`
  and `PaginateQuery.WithPage` are the three that do. Positional records are the separate rule below.
- **`<inheritdoc />` is for one thing only:** the `PaginateConfig<TEntity>` members implementing
  `IPaginateConfig`, and nowhere else — an invariant rather than a count, because the number grows with the
  interface and a stale one stops the check working. Their prose lives once on the interface — `docs/src/reference/configuration/` teaches the metadata
  read-back path as `IPaginateConfig meta = provider.GetConfig()`, so the interface is the type a consumer holds for
  them. Don't spread the tag elsewhere, and don't "fix" those members into duplicated prose. Note the compiler copies
  the tag into the `.xml` verbatim rather than expanding it (Roslyn resolves it in quick info), so it only works while
  both declarations stay in the same assembly.
- A **positional record** takes a `<summary>` on the declaration **plus a `<param>` for every positional
  parameter**. The summary alone silences `CS1591` for the record, its constructor and all its properties at
  once — but it emits **no `<member name="P:…">` entry**, so a consumer hovering `meta.TotalPages` sees nothing.
  `<param>` is what fixes that: Roslyn re-emits each one as the synthesized property's own `<summary>`
  (`DocumentationCommentCompiler`, an LDM decision shipped in VS 17.2), and the same edit serves both the packed
  `.xml` and IDE hover. Nested `<c>`, `<see cref>`, `<see langword>` and `<paramref>` survive the copy verbatim.
  Keep the summary's cross-member prose where it is — only `<param>` content reaches a property tooltip, and
  `<remarks>` stays on the type. Two consequences worth knowing: a `cref` to a positional property only resolves
  in the shipped `.xml` once that property has a `<param>`, and once a record carries `<param>` tags, `CS1573`
  turns a later undocumented positional parameter into a build error. **Do not** re-declare a positional property
  in the record body to document it — that suppresses the copy and doubles the declaration.
  **Re-declaring one to *validate* is the exception, and `PaginateLinkContext` is it.** A guard held in a field
  initializer runs at construction and **not** on `with`: a record's synthesized copy constructor copies every
  field verbatim, so the guard's own "already validated" field is carried across and the member the caller
  actually changed is never looked at. An `init` accessor is the only place that runs on both paths, and having
  one means declaring the property. Where that happens the prose moves **onto the property**, because the
  `<param>` → summary copy is gone by construction; the `<param>` tags stay anyway, because `CS1573` still wants
  them, and they shrink to a pointer rather than a second copy that can drift.
- **Argument errors eager, request errors faulted.** The four `Paginate*Async` entry points are non-`async`
  `Task`-returning wrappers around one `async` body, which is the BCL's own split: a usage error (`source`,
  `request`, `config`, `selector`, `postMap`, `projector` being `null`) throws at the call, while everything
  the *caller of the API* sent is validated inside and arrives as a faulted task. Don't make an entry point
  `async` — that moves every argument throw into the task and silently breaks a fan-out that builds its tasks
  before awaiting them.
- **Every `await` in the engine carries `ConfigureAwait(false)`**, with the one deliberate exception of
  `PaginateExceptionEndpointFilter.cs`, which is application-level code inside the host's own pipeline. Keep
  the split: a library await never captures a context, so a consumer's `postMap` and `projector` are never
  posted back to the caller's — which the projections guide promises, together with its limit: an await that
  finds its task already finished does not move at all, so they run inline under the caller's context then.
  `ContinuationContextTests` pins it, through `SqliteFixture.CreateYieldingContext(release)`: SQLite completes
  its async calls synchronously, so without an interceptor that genuinely suspends no await ever yields and a
  missing `ConfigureAwait(false)` goes unseen. **The interceptor waits on a gate the test opens only after the
  engine's synchronous prefix has returned**, and that is the fix for a flake rather than a style choice: with
  `ConfigureAwaitOptions.ForceYielding` instead, a pool thread could finish the whole query before the caller's
  thread reached the engine's await, which then continued inline and the projector saw the caller's context —
  about 2% of runs under 24-way parallel load, and three red `ci-ok`s on macOS and the postgres job. Verified by
  deleting the one on the count await: both tests fail.
- Build must stay clean under `-warnaserror` before any commit.
- **Commits:** small and incremental (one logical change each).
- **The line branches take no direct pushes.** One ruleset covers `master` and `release/*` (see *Versioning*):
  it requires a pull request with **`ci-ok`** green, signed commits and linear history, and forbids
  force-pushing or deleting the branch. So work lands as branch → PR → **squash** merge (the only merge method
  the repo allows), and a mistake already on a line branch is fixed with a follow-up commit, never with a
  rewrite. No approving review is required — a solo
  maintainer cannot approve their own PR, so demanding one would wedge the repo. Tags are a separate
  ruleset: `v*` can be created but never moved or deleted.
- **`ci-ok` is the required check, and it aggregates rather than tests anything itself.** `build-test` runs
  as a three-OS matrix, which turns its context into `build-test (ubuntu-latest)` and friends — a ruleset
  pinned to job names would need editing on every matrix change, so it is pinned to this one name instead.
  Consequences worth knowing before touching it: a **`skipped`** dependency counts as *passing* for a
  required check, so never let `ci-ok` itself be skipped by an `if:`; and the ruleset has **no bypass
  actors**, so a red gate for a reason outside the PR (an npm or nuget.org outage) blocks every merge
  including the maintainer's — the only escape is editing the ruleset.
  **A canceled run is safe, and this was measured rather than assumed:** canceling a run makes `ci-ok`
  conclude **`cancelled`**, not `skipped`, and `cancelled` is not in the set a required check accepts, so
  `mergeStateStatus` stays `BLOCKED`. That says nothing about an `if:` that skips the job on a *completed*
  run — the rule above is unchanged.
- **Never give the matrix job a static `name:`** to keep its context stable. GitHub does not append matrix
  values to an explicit name, so all three legs would report one context and the last to finish would win —
  a red Windows leg hidden behind a green Linux one.
- **The matrix is ubuntu + windows + macOS on purpose.** The engine's wire contract is invariant-culture
  parsing and its SQL is provider-translated; a Linux-only suite cannot be trusted to have exercised either,
  and the library is consumed overwhelmingly from Windows. Actions minutes are free for public repositories
  on standard runners, so the extra legs cost wall-clock and nothing else.
- Each packable project ships its **own `README.md`** as the NuGet package readme — keep it in sync with behavior.
- **GitHub Actions are pinned to a full commit SHA**, with the version in a trailing comment
  (`uses: actions/checkout@3d3c42e… # v7.0.1`). Never replace a SHA with a tag — see *Intentional decisions*.
  Dependabot bumps the SHA and the comment together; minor and patch flow through, a major is a decision.

## Versioning
The package version's **first component tracks the .NET / EF Core major it targets** — a `10.x` package pairs with
.NET 10 and EF Core 10. This is lockstep versioning, as used by `Npgsql.EntityFrameworkCore.PostgreSQL` and
`Microsoft.Extensions.*`, so the pairing is visible without reading the dependency list.

- Within a line the scheme is **`<.net>.<breaking>.<additive+fixes>`**: the middle component is reserved for the
  library's **own breaking changes** — they ride the framework major whenever possible, and a mid-cycle one bumps
  the middle component with a release-note callout. Everything else — new API surface and bug fixes alike — bumps
  the **third** component (so a release adding builder methods is `10.0.1`, not `10.1.0`).
- **A new .NET major means a new package line** (`11.x`). The engine touches expression trees, `EF.Parameter` and
  `EF.Functions`, so a rebuild against the new EF Core major is needed regardless of the version scheme: a `net10.0`
  assembly loaded against EF Core 11 can fail at runtime. Dependabot opens the `Microsoft.EntityFrameworkCore` major
  PR against `master`, which is the reminder; CI then says whether it is a plain retarget or a real port. The
  servicing line never sees that PR — its Dependabot block ignores framework majors on purpose.
  The new major also goes into the `.NET version` dropdown in `.github/ISSUE_TEMPLATE/bug_report.yml`, and a
  major whose line is no longer serviced comes out of it. Issue forms are static and read from the default
  branch only, so nothing fills that list from tags.
- **Two lines live in the repository at once, and the branch names say which is which.** `master` is always the
  newest line; the previous one lives on `release/<X>.x` (`release/10.x`). The one ruleset targets
  `~DEFAULT_BRANCH` **and** `refs/heads/release/*`, so both take PRs only, squash-merged, with `ci-ok` green,
  and `ci.yml` and `codeql.yml` run their `push` legs on both. `publish.yml` needs nothing per branch —
  trusted publishing is keyed to the workflow file and the `nuget` environment, not to a branch. Three things
  *are* branch-sensitive, and each is handled where it lives: `api-tracking` compares against the newest
  stable tag **merged into `HEAD`**, never the newest tag in the repository, because the other line's
  releases are not in this branch's history; the docs deploy runs from whichever line cut the release, so
  its build steps must stay identical on both; and **Dependabot** reads `dependabot.yml` from the default
  branch only, so the servicing line's blocks (`target-branch: release/10.x`) live in `master`'s copy.
  A new line is opened *before* it can be the default: it is prepared on `release/<X+1>.x` while `master`
  is still the old line, and the two are swapped by **renaming** (`master` → `release/<X>.x`, then
  `release/<X+1>.x` → `master`, then re-point the default branch). A rename carries open PRs' base and
  draft releases along, needs no merge method beyond squash, and the ruleset follows because it targets the
  default branch symbolically. The one precondition: no open PR may have either branch as its *head* — GitHub
  closes those. **The swap needs a bypass the ruleset deliberately lacks:** GitHub refuses to rename or
  re-point the default branch while a ruleset blocks force pushes on it and names no bypass actor, which is
  exactly this ruleset. So the *Repository admin* role is added as a bypass actor for the swap and removed
  straight after — left in place, it would make every rule here optional for the maintainer. A rename
  triggers no `push`, so dispatch CodeQL (`workflow_dispatch`) on both branches afterwards; the weekly
  schedule only ever runs on the default branch.
- **A feature is delivered to `master` first** — the newest line. It reaches the previous line only as a
  **backport**, where that line wants it: `git cherry-pick -x <squash sha>` onto a branch off `release/10.x`, a
  PR opened with `--base release/10.x` (a new PR defaults to `master`), the same title and `Backport of #<PR>`
  in its body. Linear history plus squash-only rule out a merge in either direction. Each line carries its own
  `<Version>`, `PublicAPI.Unshipped.txt` and `docs/src`, so a backport edits all three again on its branch, and
  its README links name that line's own copy (`/v10.1.x/`). After `11.0.0` GA + 3 months the previous line
  takes fixes on request only.
- **No four-part versions.** NuGet drops a zero fourth component (`10.1.0.0` *is* `10.1.0`) and treats `1`, `1.0`,
  `1.0.0` and `1.0.0.0` as equal, so the component count would flicker per release. Three components only.
- Version lives in `<Version>` in [Directory.Build.props](Directory.Build.props) — there is **no MinVer** here.
- **Prereleases** use a `-preview.N` or `-rc.N` suffix (`11.0.0-preview.1`, `10.0.0-rc.1`), dotted like .NET's
  own: `-preview.N` while the line only retargets or its breaking bundle is still landing, `-rc.N` once it is
  complete. `dotnet add package` skips
  prereleases, so **while an rc is the newest release** the install snippets in the six reader-facing
  surfaces (root `README.md`, `docs/src/index.md`, the four package READMEs) carry a `--prerelease` note. It is
  worded without a version number, so no release inside the rc series has to touch it — but the stable
  release **removes** it from all six, where it would only send readers looking for a prerelease that is
  now older than the default.

## Releasing
`publish.yml` does the publishing, triggered by **`release: published`** and nothing else. The steps a release
needs, in order — most of them are guarded, and the guard fires *after* the tag exists, so get them right first:
1. Bump `<Version>` in `Directory.Build.props` and land it **through a PR** — `master` takes no direct
   pushes, so the tag is cut from the squash-merge commit. The tag must be exactly `v$(Version)`
   (`v10.0.0-rc.1`); `publish.yml` compares them and refuses the publish otherwise, because nuget.org unlists
   but never deletes.
2. **At a `Y` bump only** (a new `X.Y` line), open its documentation copy in the **same PR as the version
   bump**: in `docs/scripts/sync-archive.mjs`, turn the previously newest line into a line entry
   (`{ segment: 'v10.1.x', line: 'v10.1.' }`) and add the new line as `WORKING_TREE`; then repoint every site URL
   in the **four package READMEs** and `<PackageProjectUrl>` in `Directory.Build.props` to `/v<new line>.x/`.
   The root README stays on the unversioned paths — it is read on GitHub against `master`, and it ships in no
   package. Both halves belong before the merge, because `verify-frozen-urls.mjs` runs inside `ci-ok` and
   fails on a README URL the build does not publish. A `Z` release touches none of this: the line's copy is
   already `WORKING_TREE`, and an older line's entry finds its newest tag at build time.
3. **At a stable release only**, move each `PublicAPI.Unshipped.txt` into its `PublicAPI.Shipped.txt`. That is
   what makes a later removal an RS0017 build error. Do **not** do it for an `-rc.N`: an rc-only member promoted
   to *shipped* cannot then be dropped before stable without fighting the analyzer.
   **At a line's first stable release** (done for `11.0.0`), also move `global.json` off the preview SDK — the
   band's floor (`11.0.100`), `allowPrerelease` removed, the workflows back to `global-json-file` — and the EF Core
   range's floor off the release candidate.
4. **`PackageValidationBaselineVersion` is bumped *after* the publish, never in the release PR.** It resolves
   through a `PackageDownload`, so pointing it at a version nuget.org does not serve yet fails **restore** with
   `NU1102: Unable to find package … with version (= x.y.z)` — the release PR's own CI, before any tag exists.
   So the release ships with the baseline still naming the *previous* version, which is also what makes the
   validation meaningful for that build. Once the packages are live, a follow-up PR raises the baseline to the
   version just published and deletes the `CompatibilitySuppressions.xml` entries that existed only against the
   superseded one (regenerate with `dotnet pack -p:ApiCompatGenerateSuppressionFile=true` rather than
   hand-editing). Skip that follow-up and the guard keeps validating against an ever-older surface, and the
   stale suppressions hide the next accidental break behind the same target. An `-rc.N` is not a baseline.
   **The baseline is always the line's own last stable release.** A new line has none until its first stable
   release, and nothing is compared until then. The older line's releases are no substitute: they hold only the
   older framework, so package validation against one compares no API and reports only the dropped framework
   (`PKV006`), and with that entry suppressed it stays green.
   **While two lines are live, check by hand after every release of the older line** that `master` lacks nothing
   it shipped. On `master`, with the new tag in place of `v10.1.3`, this prints each line of that tag's
   `PublicAPI.Shipped.txt` files that is in neither `Shipped` nor `Unshipped` here, so it should print nothing:
   `for f in src/*/PublicAPI.Shipped.txt; do git show v10.1.3:$f | grep -Fxvf <(cat $f ${f%Shipped.txt}Unshipped.txt) | sed "s|^|$f: |"; done`
5. Release notes go **on the GitHub release** — there is no changelog file, and `PackageReleaseNotes` points at
   the Releases page.
6. Publishing authenticates by **Trusted Publishing (OIDC)**, so there is no API key anywhere. The policy lives
   on nuget.org under the *owner* (not per package), keyed to repository owner + repo + `publish.yml` + the
   **`nuget` environment**. That last field is optional on nuget.org's side, but it is filled in here on purpose:
   left empty, the policy would trust any run of that workflow, gated or not. Its scope is narrowed to
   `Janzen.Pagination.*`, "push only new package versions" — so a *fifth* package needs the policy widened before
   its first publish. The "pending full activation for 7 days" wait applies to **private** repositories; for a
   public one like this the policy is active immediately.
7. `publish.yml` runs as two jobs. `build` holds no credential and does everything that executes project code —
   the tag-vs-version guard, restore, build, test, the README pin and pack — and hands the packages on as an
   artifact. `publish` declares `environment: nuget`, so the run **stops for a manual approval** (required
   reviewer, and only a `v*` tag may deploy) before it reaches the OIDC exchange; by then the suite is already
   green, which is what the approval is confirming. Approve it under *Review deployments* in the run. Nothing
   reaches nuget.org until then, which is also why a mismatched policy fails at `NuGet login` rather than
   half-way through a push. **The artifact hand-off cannot be dry-run** — `release: published` is the only
   trigger — so the first release after any change to it is its own test; cut that one as an `-rc.N`.
8. The `publish` job records a **build provenance attestation** for every packed file, and that is where it ends:
   **nothing is attached to the GitHub release.** Releases here are *immutable*, so a `gh release upload` step
   fails with `HTTP 422: Cannot upload assets to an immutable release` — learned by trying it during the
   `10.0.0` publish. Don't re-add one. Note what that costs: `gh attestation verify` compares a file digest,
   and the copy nuget.org serves has a different one, because nuget.org adds its own repository signature
   (`.signature.p7s`) to every package it accepts, which rewrites the archive. So the attestation is a
   standing public record that this repo produced those exact bytes, not something a consumer can check
   against a download.
9. A **draft** release publishes nothing. `gh release edit <tag> --draft=false` is what fires the workflow.
   Pushing a tag on its own is inert here — no workflow watches tags.
10. **Create the release with `--target <sha>`, never a branch name and never the default.** The default target
    is the default branch, and a draft keeps its target as text until it is published — so a 10.x release left
    on the default would be tagged on the 11.x line, and one targeting a branch lands on whatever merged in
    between. `publish.yml` would refuse the version mismatch, but the tag already exists by then: the tag
    ruleset forbids deleting it and the release is immutable, so the version number is burnt for good. Use the
    squash-merge commit whose `ci-ok` is green.
11. **Approve the `nuget` deployment only after the docs deploy of the same release has succeeded.** Both run off
    `release: published`; the packages' READMEs and project URL point into the site, and nuget.org renders them
    the moment the push lands.
12. **After the newer line's stable release, publish every older-line release with `--latest=false`.** The API
    defaults `make_latest` to `true` for a new release, which would hand *Latest* on the Releases page back to
    the servicing line. Before that point the older line is the newest stable one and *Latest* is right.
13. **Deprecate superseded prereleases on nuget.org, and a stable release only for a defect.** A `-preview.N` or
    `-rc.N` is marked `Legacy` once a later release is live on the gallery: every prerelease of the line except
    the newest, and when the line's stable ships, its last `-rc.N` too. Wait for the successor to appear first —
    the *Alternate package* dropdown lists only versions the gallery already serves, and a line must never be
    left with nothing undeprecated. A **stable** release is *not* deprecated for being superseded: within a line
    the third component only adds, so an older patch is not wrong, and a banner on every old patch would stop
    meaning anything. Deprecate one only for a defect a consumer should avoid (reason *critical bugs*, or
    *Other* with the explanation), never as `Legacy`. The signal a consumer sees is an IDE warning and
    `dotnet list package --deprecated`. It is set by hand under *Manage packages → Deprecation*, all four
    packages, with the same package at the successor's version as the alternate: as of October 2026 nuget.org
    has no API for it and the `dotnet nuget` CLI has no command for it. That manual cost is why a stable
    release is not deprecated by default.
    The Releases page then **mirrors nuget.org, in both directions**. A GitHub release has no deprecated state,
    but an immutable one still lets its title and notes change: a deprecated version gets a `[Deprecated] `
    title prefix and a leading `> [!WARNING]` naming the same successor nuget.org names; a version that is not
    deprecated carries neither, so lifting a deprecation takes both back off. Save the existing body first
    (`gh release edit --title … --notes-file …`) and check afterwards that only that block changed. A tag
    without a release has nothing to mirror. Read the deprecation state off the gallery page, not the
    registration API, which lags it.

## Testing
`test/Janzen.Pagination.Tests` (xunit v3) — `dotnet test Janzen.Pagination.slnx -c Release`. Three legs, all in-process,
none needing Docker:

> **[global.json](global.json) is load-bearing**: it selects the **Microsoft.Testing.Platform** runner for `dotnet test`.
> MTP v2 dropped the VSTest bridge on the .NET 10 SDK, so without that file *every* `dotnet test` here — yours, `ci.yml`
> and the guard inside `publish.yml` — fails with `Testing with VSTest target is no longer supported`. **It also pins
> the SDK**, and that pin is the single source of the .NET version for every workflow and for GitHub's *automatic
> dependency submission*, which has no file in this repository and takes the SDK from nowhere else. On a line whose
> framework is GA the pin names the feature band's floor with `rollForward: latestFeature` (`10.0.100`), which
> `setup-dotnet` installs from `global-json-file` as the newest 10.0 SDK; that is also what keeps a machine with a
> newer major installed — a checkout of the servicing line next to `master` — from building this line with the wrong
> SDK. A line in preview pins the exact rc build instead, and `global-json-file` is not exact there (it installed
> the band's newest SDK), so its workflows install the pinned version themselves and assert `dotnet --version`. That
> pin moves with the framework: **a Dependabot PR bumping `Microsoft.*` to the next rc must bump `global.json` to the
> matching SDK in the same PR** — packages built against rc.2 are not guaranteed to run on the rc.1 shared framework.

- **SQLite in-memory** — most tests. Real SQL translation, so it is what catches "the expression cannot be translated",
  and it exercises the engine's `UseDatabaseFunctions` path (`EF.Functions.Like`, `EF.Parameter`).
- **Plain `IQueryable`** (`List<T>.AsQueryable()`) — the engine's other branch (`string.IndexOf`, synchronous terminal
  operators). Also the only place date filters can be asserted, see below.
  It is additionally the only leg where `PaginateNullSafeRewriter` runs: a selector crossing a navigation
  (`p => p.Category!.Name`) compiles to a plain dereference here and threw an NRE for a row with no parent,
  where every relational provider LEFT JOINs and answers normally. The rewrite makes the two legs agree,
  **including for `$null`, which matches such a row on both** — a predicate-level guard would have answered
  "no" and quietly disagreed with the database. A value-typed member is lifted to `Nullable<T>` on the way, so
  a caller reads the rewritten expression's type rather than the member's. `NestedPathTests` is the leg's
  parity suite; seven of its nine cases fail if the rewriter is short-circuited.
- **EF Core's in-memory provider**, in `ValueShapeTests` only — the one EF Core provider with no relational column,
  where a parsed value keeps its in-memory form (`IsNonRelational`). It translates no condition on an element of a
  stored collection, so those cases leave it out.

Two SQLite limits shape what may be asserted there, and **neither is the library's doing** — both reproduce with a
plain `Where` and no engine involved:
- `DateTimeOffset` comparisons do not translate at all, so every date filter lives in `InMemoryTests`.
- Decimals are stored as TEXT and the collation parses them with the **current culture**, so ordering a decimal throws
  outright on a machine whose decimal separator is not a dot. Order and range over `Rank` (an `int`) instead; `Price`
  is only ever tested for equality.

**The whole suite runs serially**, via `parallelizeTestCollections: false` in
`test/Janzen.Pagination.Tests/xunit.runner.json` (copied to the output by an explicit `Content` item). The
engine has three process-wide mutable statics — `PaginateLikeDefaults.Strategy`, `PaginateTypeSupport`'s
registries and `PaginateConfigDefaults.Shared` — and a `[Collection]` **cannot** isolate a test that assigns
one: xunit serializes *within* a collection but runs different collections in parallel, so a class holding a
mutated static still overlaps every other collection. `Shared` is what made that concrete rather than
theoretical, because every `Build()` in the assembly reads it. Verified by a throwaway probe: with
`parallelizeTestCollections: true` a pair of two-collection tests asserting "only one of us is live" fails,
with `false` it passes. The suite is ~2–3s either way. The `[Collection("LikeDefaults")]` /
`[Collection("ConfigDefaults")]` attributes stay as documentation of the hazard, and such tests still restore
the static in `Dispose`. Note `[assembly: CollectionBehavior(DisableTestParallelization = true)]` is **not**
the way to do this here: it is `[Obsolete]` in xunit v3 and `-warnaserror` rejects it, while its replacement
`ParallelizationAttribute` does not exist in 4.0.0.

`PaginateTypeSupport` is process-wide **and append-only** — a registration cannot be undone. Tests that
register anything therefore key it to a type declared in the test file itself, so it can never be reached by
another test.

The test project is named in the core project's `InternalsVisibleTo` list, alongside the two add-on packages.
Use it sparingly — the point is behavior, not internals — but two invariants have no behavior to assert
against and are tested directly: `PaginateValueConverter`'s UTC `DateTimeKind` (a `DateTime` compares by
ticks, so the wrong `Kind` changes nothing in memory and nothing in the SQL SQLite emits; it shifts the
instant only on a provider that converts, on a server off UTC — a behavioural test would pass in CI either
way), and `PaginateExpressionUtils.EscapeLikePattern`'s `[` (only SQL Server reads it as a range).

- **PostgreSQL**, in CI. Native `ILIKE` and its `ESCAPE` behavior need a real server, so they run in a
  dedicated `ci.yml` job against a `postgres:18.7` service container, gated on `JANZEN_TEST_POSTGRES` and
  skipped when it is unset — which is why `dotnet test` is still green locally without one. See
  [SETUP.md](SETUP.md) for running that leg yourself. The job is a `needs:` of `ci-ok` and carries no `if:`
  of its own, for the reason under *Conventions*.

## Intentional decisions — do NOT "fix" these
- **net11.0-only** — a line targets exactly the framework its major tracks. EF Core is not compatible across
  majors, so `net10.0` is served by the 10.x line on `release/10.x`, not by a second target here. Don't
  re-introduce multi-targeting.
- **The four packages compile with runtime async** (`<Features>runtime-async=on</Features>`), set in
  `Directory.Build.targets` and not in the props, because it is conditioned on `IsPackable`, which the test
  project sets in its own body — the props are evaluated before that and cannot see it (the props file already
  says the same about `CS1591`). The test project stays on compiler state machines on purpose, so the suite
  calls the library the way ordinary consumer code does. The compiler rewrites only methods carrying `async`,
  so the four `Paginate*Async` wrappers stay plain `Task`-returning methods and the argument-errors-eager split
  under *Conventions* is untouched. `AsyncContractTests.The_packages_are_runtime_async_and_the_entry_points_stay_plain`
  guards all of it: no method in the four assemblies carries `AsyncStateMachineAttribute`, `PaginateCoreAsync`
  carries `MethodImplAttributes.Async` (so the scan cannot pass by finding no async code at all), and the
  wrappers do not. The targets file lists itself as a `CustomAdditionalCompileInputs` item, because a changed
  `Features` value alone does not invalidate `CoreCompile`: adding the file first left the previous binaries in
  place under a green incremental build, and the test then reported state machines a clean build does not have.
  An edit to the file now recompiles (measured); **deleting it is the one change that cannot**, since a
  missing input is not a newer one, so rebuild with `--no-incremental` after that. **Re-decided at `11.0.0` and
  kept**: the preview label is gone in .NET 11 GA, and the one cost is that Mono cannot execute it, which leaves
  Blazor WebAssembly (still Mono in .NET 11) unsupported — documented under *Requirements* in the getting-started
  guide. The setting is per assembly, so a consumer's own `Features` cannot undo it. Turning it off is deleting
  the `Features` property group in `Directory.Build.targets` and, in the reflection test, both flag-dependent
  assertions — the empty `AsyncStateMachineAttribute` scan and the `MethodImplAttributes.Async` check on
  `PaginateCoreAsync` — while the check that the four wrappers are not async stays, since it holds either way.
- **Value resolution order is registry → built-ins → `IParsable<TSelf>` → 400**, and the registry going *first* is
  the load-bearing part: consulted last (as it was before 10.0.3) a registration for an already-built-in type was a
  silent no-op, so everyone it affected was someone who tried to override and never found out. Don't move it back
  below the built-in table. The `IParsable` fallback has **no opt-out knob** on purpose — parsing only ever runs for
  a field the consumer declared filterable, so whitelisting a field of type `T` *is* the opt-in.
- **`DateOnly`/`TimeOnly` parse with `TryParseExact` against pinned ISO formats, not `Parse`.** The BCL's `Parse` is
  lossy in opposite directions — it reads `2026-01-03T10:00:00` as a `DateOnly` and drops the time, and reads the
  same string as a `TimeOnly` and drops the date — so a caller asking about one moment would silently match a whole
  day. Same reasoning as the NodaTime `Instant` parser refusing a bare date. Don't "simplify" either back to `Parse`.
- **NodaTime has no ISO-8601 duration pattern** — `DurationPattern.JsonRoundtrip` is the colon form (`2:30:00`)
  despite the name, verified against NodaTime 3.3.3. The ISO leg (`PT2H30M`) therefore goes through `XmlConvert`,
  mirroring how the engine reads a `TimeSpan`. Don't replace it with a NodaTime pattern that does not exist.
- **`[RequiresUnreferencedCode]` / `[RequiresDynamicCode]`** on **every public member that reaches the
  reflective surface** — the four `Paginate*Async` entry points and the two composers, but also the
  configuration builder, `WithPagination<T>()`, the OpenAPI transformer and the NodaTime registration. The
  engine builds expression trees and uses reflection, so it is **not** trim/AOT-safe, and silence on an
  unannotated member is indistinguishable from a declaration that it is safe. `EnableTrimAnalyzer`,
  `EnableAotAnalyzer` and `EnableSingleFileAnalyzer` are on repo-wide in
  [Directory.Build.props](Directory.Build.props) under `-warnaserror`, so a reflective path added without an
  annotation **fails the build** — that is the mechanism, not a side effect. `IsTrimmable` / `IsAotCompatible`
  stay absent: annotating declares the library is not trim-safe, those two would claim it is.
- **Auto-projection maps constructor parameters** (records / positional ctors), **not** settable properties — projection
  DTOs should be records. This is by design, not a bug.
- **`nuget.config` lists nuget.org only** and clears machine sources — deliberate, for reproducible restores. nuget.org
  is both the restore source and the publish target; publishing authenticates via Trusted Publishing (OIDC), so there is
  no API-key secret in the repo.
- **Embedded PDBs, not a `.snupkg`.** `DebugType=embedded` in [Directory.Build.props](Directory.Build.props);
  `IncludeSymbols` / `SymbolPackageFormat` are deliberately gone, and the two cannot coexist anyway — an embedded
  PDB leaves no `.pdb` file for a symbols package to hold. What it buys: stepping into these sources needs nothing
  configured on the consumer's side, no symbol server and no separate download, and it works offline. That is worth
  the ~50–200 KB per package. SourceLink itself is in-box in the .NET SDK — there is no `Microsoft.SourceLink.*`
  reference to add, only `PublishRepositoryUrl` / `EmbedUntrackedSources` / `ContinuousIntegrationBuild`, which are
  already set.
- **`.slnx` + lock files** — enabling `RestorePackagesWithLockFile` on the `.slnx` restore fails with
  `Invalid framework identifier ''`; lock files are intentionally not enabled at the solution level.
- **The assemblies are not strong-named**, and this was decided at `10.0.0` rather than left open. Adding a
  strong name later changes assembly identity, which is a breaking change for every consumer, so it is a
  one-way door that has to be walked through before the first stable release or not at all. Against it:
  a modern-.NET-only package means no GAC and no binding redirects, and the .NET runtime does not verify
  strong-name signatures. The only cost is `CS8002` on consumers who strong-name their own assemblies.
  **Reconsidered at `11.0` and kept**: nothing changed on either side, and signing would still mean a key in
  the repository and a `PublicKey=` on every `InternalsVisibleTo` entry for no runtime effect. Don't add
  `SignAssembly` to an `11.x` build; the next framework major reopens it only on a concrete consumer request.
- **The binder carries `limit=-1` through; the *config* decides.** `PaginateQueryParser` parses `limit` with
  `AllowLeadingSign` and accepts `-1` specifically, because it has no configuration and cannot know whether
  this resource opted in. Dropping it there — which is what the original positive-only parser did — makes
  `AllowUnlimited` unreachable over HTTP while OpenAPI advertises it, and the tests miss it because they build
  `PaginateQuery` directly. The gate is unchanged and still `ParseLimit`: without `AllowUnlimited` the value
  gets the ordinary `must be between 1 and N` 400. Everything else negative stays a binder-level 400.
- **`$null` is decided from the field's *declared* type, never the expression's.** The in-memory rewriter
  lifts a value-typed nested member to `Nullable<T>` so it has somewhere to put "absent"; reading that lifted
  type in `BuildNullExpression` would make `$null` match a row with a missing parent in memory and match
  nothing on any relational provider, which answers from the declared type. So a non-nullable field reports
  "no row is null" on both legs, nested or not — and "has no category" is expressed by filtering the nullable
  FK, not the joined key.
- **Navigation stops where the offset guard does.** `meta.totalPages` stays the honest page count, but
  `links.next` / `links.last` / `meta.hasNextPage` are drawn from `NavigablePages`, which clamps to what
  `WithMaxOffset` allows. Otherwise a config hands out a `next` link to a page it then answers with a 400, and
  a client that pages by following links walks into a hard error instead of the end of the collection.
- **`WithTieBreaker` is required at `Build()`, and required outright** — not "a `DefaultSortBy` *or* a
  tie-breaker". The weaker form does not hold: a default-sort field is filtered through `When(...)` while the
  tie-breaker is not, so a config whose only default is disabled for a caller would pass that check and still
  have nothing to order by. Shipped in `10.1.0` as the library's own breaking change, deliberately not held
  for `11.0`. What it deleted: the runtime `400 Pagination requires a deterministic sort order …`, its row on
  `reference/errors/`, and the `keys.Count == 0` guard in `ResolveSorts` — a configuration defect reported as
  a client error, which stayed invisible for as long as every caller happened to send `sortBy`. Note the
  break is **behavioural, not binary**: `dotnet pack` stays silent because the `SortBy` nullability change is
  an annotation, not a signature, so `PublicAPI.Shipped.txt` (RS0017) is the only guard that fires. Don't add
  an opt-out; a knob that disables a correctness guarantee is a knob someone will turn.
- **`limit=-1` is opt-in per resource and its row ceiling is mandatory.** `AllowUnlimited(maxRows)` has no
  argument-less form, and `PaginateConfigDefaults` deliberately cannot carry it: a global "unlimited is fine"
  is a promise about table sizes nobody can make. The engine fetches `maxRows + 1` so "exactly at the ceiling"
  and "over it" are distinguishable, skips the count entirely (the fetched set *is* the count — one query, not
  two), and echoes `itemsPerPage` as the actual row count rather than the requested `-1`. `page` must be 1;
  `-2` and `0` stay `400` with or without the opt-in. Don't add a bare `AllowUnlimited()`.
- **Unknown query parameters are ignored.** The binder reads exactly six inputs (`page`, `limit`, `sortBy`, `search`,
  `searchBy`, `filter.<field>`); anything else (`offset`, `utm_*`, …) is dropped and the request pages normally.
  API-audit tools report this as "invalid value silently accepted" — it is a false positive. Strict binding would
  reject consumers' own tracking parameters, so don't add it. `page` and `limit` themselves are validated → `400`.
- **`null` links are serialized, not omitted.** No `JsonIgnore` on `PaginatedResponse<T>.Links` or on the four
  `PaginatedLinks` members. `"next": null` is a value the client needs — it is how it learns this is the last page —
  and keeping the keys means `links` has the same shape on every page, so a client never has to distinguish "no next
  page" from "this API does not send a next link". Payload-size linters suggest dropping nulls; don't. Nothing here is
  sensitive enough to justify stripping it from a response.
- **Actions are SHA-pinned and `dependabot.yml` ignores nothing for them.** A tag is a moving pointer the upstream
  owner can repoint; `publish.yml` exchanges an OIDC token for a live nuget.org push key, so anything running in that
  job can publish under the maintainer's name. All three workflows are pinned so the convention has no exceptions to
  remember. Don't "tidy" a SHA back into `@v7`, and don't re-add an `ignore` for minor/patch — a SHA doesn't follow
  releases, so ignoring those updates freezes the pins permanently.
- **`publish.yml` triggers on `release: published` only**, and `TAG` reads `github.event.release.tag_name` with **no**
  `|| github.ref_name` fallback. Both are load-bearing: a run without a release would otherwise carry a branch name
  into the tag-vs-version guard and push whatever version happened to be committed. nuget.org unlists, never deletes.

## Verifying a change
1. Build clean (warnings = errors): `dotnet build Janzen.Pagination.slnx -c Release -warnaserror`.
2. `dotnet test Janzen.Pagination.slnx -c Release` — green, and **add a case for what you changed**. Behavior with no
   test is behavior nothing will notice losing.
3. Touched the public API? Update the affected package `README.md`, the XML docs and `docs/src/guide/` — a public-API
   change is a versioning decision. Run `dotnet pack Janzen.Pagination.slnx -c Release --no-build`: package
   validation compares the packed assembly against the released baseline, so an accidental break surfaces here
   rather than in `publish.yml` after the tag exists.
   **Read "touched the public API" as the emitted metadata, not the signature list**, and pack whenever a
   `public` member's *shape* changed even though its signature did not. Rewriting an auto-property's accessor by
   hand drops `CompilerGeneratedAttribute` from it, which package validation reports as `CP0014`; the edit that
   did it looked like an implementation detail and passed build, test, and the docs build untouched.
   **Only the ubuntu CI leg runs `Pack`** — it is `skipped` on windows and macOS — so a local Windows loop cannot
   substitute for it, and a green three-OS matrix does not mean three machines validated the packages.
   `Microsoft.NET.ApiCompat.ValidatePackage.semaphore` under each project's `obj/` makes a repeat pack a no-op, so
   delete those and pass `-v:n` when you need to *see* `APICompat ran successfully` rather than assume it.
   A **deliberate** break is recorded, not silenced by hand —
   `dotnet pack -p:ApiCompatGenerateSuppressionFile=true` writes the project's `CompatibilitySuppressions.xml`,
   and that file then reads as the release's breaking-change inventory.
   **An internal that an add-on package calls is frozen within a line like a public member.** The three add-ons use
   the core's internals and accept any newer core, so a consumer may run a released add-on on a newer core: a
   renamed, removed or re-signed internal then fails at run time with a `MissingMethodException`. Build, tests and
   `pack` are all green about it, since here everything compiles together. Look for a use in
   `Janzen.Pagination.AspNetCore`, `.PostgreSql` and `.NodaTime` first, in the released version, and keep the old
   member when there is one.
4. `graphify update .` to refresh the graph.
