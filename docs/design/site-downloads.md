# Download section on the project site

Tracked in [#80](https://github.com/jkruza/allmytasks/issues/80); the file list was refined in [#88](https://github.com/jkruza/allmytasks/issues/88) and a timing race fixed in [#92](https://github.com/jkruza/allmytasks/issues/92). Builds on [project-site.md](project-site.md).

## Goal

The site links to the newest GitHub release and, only when it is newer than that release, the newest
prerelease. A prerelease older than the current release is never shown. If either is missing, the card says
"Not available now" and links to all releases on GitHub. The section updates by itself whenever a release is
published, edited or deleted; nobody edits `site/index.html` for a release.

## Design

- **Rendered at build time.** The page stays static, with no JavaScript and no request from the visitor's
  browser to GitHub (see project-site.md). The `Pages` workflow reads
  `GET /repos/{repo}/releases` with `gh api --paginate --slurp` and runs
  `.github/pages/render_downloads.py`, which replaces everything between `<!-- downloads:start -->` and
  `<!-- downloads:end -->` in `site/index.html` before the site is uploaded. The committed file keeps the
  "Not available now" fallback between the markers, so it is valid on its own.
- **Selection.** Drafts are ignored. The release is the newest non-prerelease by `published_at`; the prerelease
  is the newest prerelease by `published_at`, shown only if it was published after the release (or if no
  release exists). A newer release therefore hides older prereleases on its own.
- **Output.** Each card has the release name, date, a button to the GitHub release page ("Download from the GitHub
  release" or "...prerelease") and a list of its files, one link per line. Only installable packages (`.msi`, `.AppImage`, `.deb`, `.rpm`,
  and `.dmg`/`.pkg` once macOS packaging exists) and `SHA256SUMS.txt` are listed, checksums last. Archives
  (`.zip`, `.tar.gz`) and build leftovers (such as `.wixpdb`) are left out; they remain on the release page, which the
  button links to. macOS has no package yet, so it shows no macOS file until one exists ([#59](https://github.com/jkruza/allmytasks/issues/59)). All text is HTML-escaped and links must be
  `https://github.com/...`, otherwise they fall back to the releases page.
- **Triggers.** Pages deploys on `release` (published, edited, deleted, unpublished), on pushes to `main` that touch
  `site/**` or `.github/pages/**`, on manual dispatch, and on a daily schedule as a safety net.
- **Why a `redeploy` job.** A `release` event runs on the release's tag, and the `github-pages` environment normally
  only accepts deployments from `main`. So on a release event the workflow does not deploy; a small job runs
  `gh workflow run pages.yml --ref main` (permission `actions: write`; the event is exempt from the rule that
  `GITHUB_TOKEN` events do not start workflows) and the dispatched run deploys from `main`.
- **Waiting for the API.** The release event can fire before the new release appears in the releases list (seen with
  v0.7.0-alpha: the site kept the old release until Pages was re-run by hand). So `redeploy` passes the release tag and event
  type (`release_tag`, `release_action` dispatch inputs) and `.github/pages/fetch_releases.py` polls the list every 15
  seconds, for up to 6 minutes, until it agrees with the event: published or edited means the tag is there and not a draft;
  deleted means it is gone; unpublished means it is gone or a draft. If it never agrees the run continues with a
  warning and the daily run corrects the site. Runs started by a push, the schedule or by hand pass nothing and do not wait.
- **Release events and drafts.** `release.yml` creates a *draft*. Drafts fire no event; publishing it by hand does,
  and that is what updates the site. Releases created by a workflow using `GITHUB_TOKEN` would not start the
  Pages workflow, which does not apply here because a person publishes the draft.

- **Separate `build` and `deploy` jobs.** `build` tests, renders and uploads the `github-pages` artifact; `deploy`
  (`needs: build`, with the environment) only runs `actions/deploy-pages`. If the deploy step hits a transient GitHub
  error, use "Re-run failed jobs": it reruns `deploy` against the existing artifact. With one combined job, a re-run
  uploaded a second artifact with the same name and `deploy-pages` failed with "Multiple artifacts named
  github-pages" (run 47857024503, [#161](https://github.com/jkruza/allmytasks/issues/161)).

## Testing

`.github/pages/test_render_downloads.py` and `test_fetch_releases.py` (standard-library `unittest`) cover the selection rules, the empty
fallback, escaping, link validation and the waiting logic. The Pages workflow runs it before every deploy.

## Not included

- Per-OS "best download" detection; the file list on each card is enough for now.
- Release notes on the site.
