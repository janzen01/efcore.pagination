# Janzen.Pagination — Development Environment Setup

One-time machine setup needed before `dotnet build` works. This is onboarding for working **on** the library —
usage docs for *consuming* the packages live in [README.md](README.md) and each package's own README.

## Prerequisites

- **.NET 11 SDK** — the exact build [global.json](global.json) pins (the repo is `net11.0`-only). The
  servicing line, `release/10.x`, pins the .NET 10 SDK instead; keep it in a worktree of its own
  (`git worktree add ../efcore.pagination-10.x release/10.x`) rather than switching branches, so each checkout
  builds with its own SDK and keeps its own `obj/`.
- **git**
- **Node 24 + pnpm** — only if you touch the documentation site under `docs/`. Nothing in `src/` or `test/` needs
  them, so skip this unless you are editing docs.

No database or extra services are required — the four `Janzen.Pagination.*` projects restore from nuget.org and build
on their own.

## 1. Clone & restore

```powershell
git clone https://github.com/janzen01/efcore.pagination.git
cd efcore.pagination
dotnet restore Janzen.Pagination.slnx
```

Restore pulls from **nuget.org only** ([nuget.config](nuget.config) clears machine-level sources for reproducible
builds), so **no credentials are needed to build the repo**.

## 2. Build

```powershell
dotnet build Janzen.Pagination.slnx -c Release -warnaserror
```

`TreatWarningsAsErrors=true` ([Directory.Build.props](Directory.Build.props)) — warnings fail the build. Keep the tree
warning-clean. There is no exemption for the packable projects: a public member without an XML doc comment is
`CS1591`, and therefore a build error. Only `test/Janzen.Pagination.Tests` suppresses it, scoped in its own `.csproj`.

## 3. Test

```powershell
dotnet test Janzen.Pagination.slnx -c Release
```

`test/Janzen.Pagination.Tests` runs entirely in-process — a SQLite in-memory database for real SQL translation and a
plain `IQueryable` for the engine's non-EF path. **No database server and no Docker are needed.** See *Testing* in
[CLAUDE.md](CLAUDE.md) for what each leg covers and which assertions SQLite cannot support.

### Optional — the PostgreSQL leg

One test class asserts what neither leg above can reach: native `ILIKE`, its case semantics against the portable
`LIKE` on the same server, a caller's wildcard against a genuine `ESCAPE '\'`, and the nul byte PostgreSQL refuses at
the protocol boundary. It is gated on a connection string, so it runs only where one is supplied:

```powershell
$env:JANZEN_TEST_POSTGRES = "Host=localhost;Port=5432;Database=janzen_pagination_dev;Username=postgres;Password=..."
dotnet test Janzen.Pagination.slnx -c Release
```

**The database it names is dropped and recreated**, and so is a second one with `_shapes` added to that name, which
stays on the server. Point it at a throwaway one. CI supplies the variable from a
`postgres:18.6` service container on the Ubuntu runner — service containers are Linux-only on GitHub-hosted runners,
which is why that leg is not on the three-OS matrix — and the job is part of `ci-ok`, so the assertions are never
skipped anywhere that decides whether code merges.

## 4. Graphify — code knowledge graph (for AI agents)

The repo uses a `graphify` knowledge graph; [CLAUDE.md](CLAUDE.md) routes codebase questions through it first. The graph in [graphify-out/](graphify-out/) is **not committed** (reproducible from source, no API
cost) — generate it yourself after cloning.

### 4.1 Install the CLI

```powershell
winget install astral-sh.uv      # uv (skip if already installed)
uv tool install graphifyy        # graphify CLI
graphify install                 # finish setup — deps, skill, etc.
```

Install reference: <https://github.com/safishamsi/graphify#install>. Verify with `graphify --version`.

### 4.2 Wire up the agent hooks

The hooks make the agent run `graphify query` before grepping/reading raw source:

```powershell
graphify claude install   # Claude Code hooks → .claude/settings.json
```

### 4.3 Keeping the graph current

After modifying code, refresh the graph (AST-only, **no LLM/API cost**):

```powershell
graphify update .
```

The semantic layer needs an AI-provider token, but inside an interactive Claude Code session the host model performs
extraction and no token is required.

## Optional — the documentation site

The site under `docs/` is a [VitePress](https://vitepress.dev) project, published to GitHub Pages by
`.github/workflows/docs.yml` when a stable release is published — not on a push to `master`, so a documentation
change goes live with the next release rather than on merge. `pnpm` comes from corepack, pinned by the
`packageManager` field.

The site is versioned: `docs/src` is the current line and is served at the site root, and one copy per
released line — the current one included — is generated into `docs/archive/` and served at `/v<line>.x/`
before every dev server and build. The current line's copy is read from the working tree, but only the files
git tracks, so an untracked draft cannot be archived and advertised from a build CI will not reproduce. That directory is **not in
git** — it is rebuilt from the release tags, so **a clone needs its tags** (a shallow one will not build).
Edit `docs/src`; the archive is regenerated and any change to it is discarded.

```bash
cd docs
pnpm install
pnpm docs:dev      # local preview with hot reload
pnpm docs:test     # the script tests alone, which docs:build runs first
pnpm docs:build    # what CI runs
```

`pnpm docs:build` ends by checking that every URL already published inside a released package README still exists
in the output. If that check fails, a page was renamed in a way that turns a shipped link into a 404 — read
`docs/scripts/verify-frozen-urls.mjs` before "fixing" it.

## Optional — publishing (maintainers)

Releases are tag-driven. The version's first component tracks the **.NET / EF Core major** the package targets, so
tags look like `v10.1.0` — see *Versioning* in [CLAUDE.md](CLAUDE.md) for the policy.

1. Move the entries from each `src/*/PublicAPI.Unshipped.txt` into the matching `PublicAPI.Shipped.txt`. This is what
   marks the surface as released; `RS0017` then fails the build if a member is later removed.
2. Bump `Version` in [Directory.Build.props](Directory.Build.props) and open a pull request — `master` takes
   no direct pushes, so the tag is cut from the squash-merge commit.
3. **At a `Y` bump only** (a new `X.Y` line), in the same pull request: pin the previously newest line to its
   last tag in `docs/scripts/sync-archive.mjs`, add the new line as `WORKING_TREE`, and repoint every site URL
   in the four package READMEs to `/v<new line>.x/`. Skipping this leaves the previous line pinned to
   `WORKING_TREE`, which then serves the *newer* line's content under the older line's frozen URL. Then
   dispatch `docs.yml` so `/v<new line>.x/` is live **before** the packages that advertise it are pushed.
4. Tag and publish the release:

```powershell
git tag v10.1.0
gh release create v10.1.0 --generate-notes
```

Publishing a GitHub Release runs [.github/workflows/publish.yml](.github/workflows/publish.yml), which builds, packs,
and pushes the four `Janzen.Pagination.*` packages (+ `snupkg` symbols) to **nuget.org**. Authentication uses
[Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing): the workflow exchanges a GitHub
OIDC token for a short-lived API key, so there is no long-lived secret to store or rotate. Release notes live on the
tag/release — there is no `CHANGELOG` file in the repo.

## Troubleshooting

| Symptom                                                      | Cause                                               | Fix                                                                                    |
|--------------------------------------------------------------|-----------------------------------------------------|----------------------------------------------------------------------------------------|
| `error NETSDK1045: ... does not support targeting .NET X.0`  | the SDK `global.json` pins is not installed         | install that SDK; confirm with `dotnet --list-sdks`                                    |
| build fails with `warning ... treated as error`              | `TreatWarningsAsErrors=true`                        | fix the warning — nothing is exempt in `src/` (`CS1591` included: document the member)  |
| `restore` → `Invalid framework identifier ''`                | `.slnx` + `RestorePackagesWithLockFile` interaction | don't enable lock files at the `.slnx` level (see CLAUDE.md → *Intentional decisions*) |
