# PowerX homepage

The static page published to GitHub Pages at https://nowalski.github.io/Power-X/. No build
step and no dependencies: `index.html` carries its own CSS, everything else is in `assets/`,
the interactive demo included.

## Assets

| File | Purpose |
|---|---|
| `assets/mark.png`, `mark-1024.webp`, `mark-180.png` | Logo mark (512, 1024 and 180 px) |
| `assets/wordmark.png` | Logo plus wordmark |
| `assets/favicon.ico`, `favicon.png` | Favicons |
| `assets/<page>-dark.webp`, `<page>-light.webp` | App screenshots for the page, 1584x991. The Dark / Light switch on the page picks one. |
| `assets/shot-*.png` | The four screenshots in the main README. `shot-home.png` is also the link preview. |

Take the screenshots in demo mode (`POWERX_DEMO=1`, `POWERX_THEME=Dark` or `Light`,
`POWERX_WINDOW_SIZE=1600x1000`) and replace both themes when a page changes.

The page has one dark, neutral theme, because the logo is drawn for a dark ground. The Dark / Light
switch in "Look around the app" only swaps the screenshots. That menu is built by the inline script
from the `data-group` and `data-title` attributes; without JavaScript all pages are simply listed.

`404.html` is what GitHub Pages serves for a missing path, at any depth, so it links everything
with absolute `https://nowalski.github.io/Power-X/` URLs. `robots.txt` and `sitemap.xml` list the
single page.

## The playground

The window at the top of the page is a demo of the app, rebuilt in HTML with sample data. It reads
nothing from the visitor's PC, sends nothing and stores nothing.

| File | Holds |
|---|---|
| `assets/playground.css` | The window's look. Every colour and the number font are variables in the first two blocks, one per app theme. |
| `assets/playground-data.js` | The sample data. The tweaks are copied from `docs/TWEAK_CATALOG.md` and the profiles from `OptimizationProfile.cs`, so update them when those change. |
| `assets/playground.js` | The pages (`P`), what the buttons do (`acts`) and the guided tour (`TOUR`). |

The tour presses the window's real controls and starts by itself when the window comes into view,
except for visitors who asked for reduced motion. The first click or key in the window stops it.
When an app page changes, change its function in `P` and check the tour step that points at it.
The colours are those of `ResourceColor` in `src/PowerX.App/Design.cs`. `playground.css` also loads
on the homepage itself, so start a rule with `.pgw` when the page uses the same class name.
Without JavaScript, or if a file fails to load, `home-dark.webp` is shown instead.

## Download links

The two download buttons link straight to the page's version (for example
`releases/download/v0.1.26/PowerX-Setup-0.1.26-win-x64.msi`), so bump every version string at
release time: the `data-version` text, the two download links and file names, the three
`SHA256SUMS.txt` links, the `Get-FileHash` example, the release-notes link, `CURRENT` in the inline script, and
`softwareVersion` / `releaseNotes` in the JSON-LD. Deploy the page after the release assets exist.

A small script then asks the public GitHub API for `releases/latest` (one anonymous request, no
cookies, no referrer). If that release is the same version, it shows the release date and
the size and SHA-256 of both files. If it is newer, it also switches the version text and both
buttons to that release's assets, but only when the asset names match
`PowerX-Setup-<v>-win-x64.msi` / `PowerX-<v>-portable-win-x64.zip` under that tag. Any failure
(offline, rate limit, an older tag, unexpected names) leaves the hard-coded links alone.

## Deploy

[`.github/workflows/pages.yml`](../.github/workflows/pages.yml) publishes this folder on every
push to `main` that touches `site/`. It needs **Settings, Pages, Build and deployment, Source:
GitHub Actions** set once on the repo.

To preview locally, open `index.html` in a browser, or run `python -m http.server 8000` from
this folder.

## Honesty rules

The page must not claim a release that has not happened, link to a download that does not
exist, or overstate what works. When there is no current release, say so.
