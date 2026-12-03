# Witnix website

The landing page at <https://raphaelm22.github.io/Witnix/>: plain HTML and CSS, no build step, no libraries, no external requests, no trackers, system fonts. A few lines of vanilla JavaScript add scroll-reveal animations as progressive enhancement: without them (or with `prefers-reduced-motion`) the page is complete and static.

```
site/
  index.html          English (canonical, x-default)
  pt-br/index.html    Portuguese (Brazil), linked to the English page with hreflang
  css/style.css       design system (tokens: 8 px spacing, 1.25 type scale, color roles, radii, shadows, motion) and components;
                      Dracula (dark) and Hero (light) palettes from src/Witnix.App/App.axaml, chosen by prefers-color-scheme
  js/main.js          scroll reveal (IntersectionObserver) and the header shadow; adds html.js only when motion is allowed
  img/og.svg          source of the social preview image
  img/og.png          1200x630 social preview, rasterized from og.svg (committed)
  img/apple-touch-icon.png  180x180, rasterized from docs/witnix-icon.svg (committed)
  robots.txt, sitemap.xml
  copy-assets.ps1 / copy-assets.sh   copy screenshots and icons from docs/ for a local preview
```

Screenshots and icons are **not** stored in `site/`: `docs/screenshots/*.png`, `docs/icon.ico` and `docs/witnix-icon.svg` are the single source, copied into the site at deploy time (and by the copy script for a preview). `site/.gitignore` keeps the copies out of git.

All links are relative, so the page works both at a domain root and under the `/Witnix/` subpath. Only the canonical, hreflang, Open Graph, JSON-LD, robots and sitemap URLs are absolute, and they point at `https://raphaelm22.github.io/Witnix/`.

## Icons

The icon sprite (inlined at the top of `<body>` in both pages, between `<!-- icons:start -->` and `<!-- icons:end -->`) is built from `docs/design/icons-site/icons.json` (style `witnix-duo`: the app's `witnix-line` construction plus a soft tint, `currentColor`). To add or change an icon, edit `icons.json`, then from the repository root:

```powershell
python <generate-icons skill>/scripts/validate.py docs/design/icons-site/icons.json
python <generate-icons skill>/scripts/build.py docs/design/icons-site/icons.json --out docs/design/icons-site --framework svg
python docs/design/icons-site/to_site.py   # inlines the sprite (plus the GitHub mark) into both pages
```

Use an icon with `<svg class="icon" aria-hidden="true" focusable="false"><use href="#search"/></svg>`. The sprite is inlined in each page, so icons also show when `index.html` is opened straight from disk.

## Preview locally

From the repository root:

```powershell
pwsh site/copy-assets.ps1        # or: sh site/copy-assets.sh
python -m http.server 8000 -d site
```

Open <http://localhost:8000/> and <http://localhost:8000/pt-br/>. Opening `index.html` straight from disk also works, except that `pt-br/` and `./` links open folder listings instead of the page.

## Publish with GitHub Pages

GitHub Pages is free for public repositories.

1. Push `site/` and `.github/workflows/pages.yml` to `main`.
2. In the repository, open **Settings > Pages** and set **Source** to **GitHub Actions**.
3. Run the **Pages** workflow from the **Actions** tab (or push a change under `site/` or `docs/screenshots/`). It deploys to `https://raphaelm22.github.io/Witnix/`.

The workflow runs on pushes to `main` that touch `site/**`, `docs/screenshots/**`, the icons or the workflow itself, and on demand (`workflow_dispatch`).

### Regenerating og.png

After editing `img/og.svg`, rasterize it at 1200x630 with any SVG renderer, for example headless Edge or Chrome on an HTML page that shows the SVG at that size:

```powershell
& "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe" --headless=new --hide-scrollbars `
  --force-device-scale-factor=1 --window-size=1200,630 --screenshot="$PWD\site\img\og.png" "file:///$PWD/og-wrapper.html"
```

where `og-wrapper.html` is `<body style="margin:0"><img src="site/img/og.svg" width="1200" height="630">`. Inkscape (`inkscape og.svg -o og.png -w 1200 -h 630`) or `rsvg-convert -w 1200 -h 630` work as well; the SVG uses Segoe UI, so render it on Windows or expect another font.

## Fallback: Cloudflare Pages (if the repository stays private)

GitHub Pages needs a public repository on the free plan. Cloudflare Pages' free tier deploys from a private repository too.

1. In the Cloudflare dashboard, open **Workers & Pages > Create > Pages > Connect to Git**, authorize GitHub and pick `raphaelm22/Witnix` (you can grant access to that repository only).
2. Set up the build:
   - **Production branch:** `main`
   - **Framework preset:** None
   - **Build command:**
     ```
     mkdir -p site/img && cp docs/screenshots/*.png site/img/ && cp docs/icon.ico site/favicon.ico && cp docs/witnix-icon.svg site/img/icon.svg
     ```
     (leave it empty only if you commit the copies into `site/`, which `site/.gitignore` currently prevents)
   - **Build output directory:** `site`
   - **Root directory:** leave empty (repository root)
3. **Save and Deploy.** The site is served at `https://<project>.pages.dev/`, at the root rather than under `/Witnix/`; the relative links work there unchanged.
4. Replace `https://raphaelm22.github.io/Witnix/` with the new address in both `index.html` files (canonical, hreflang, `og:url`, `og:image`, `twitter:image`, JSON-LD), in `robots.txt` and in `sitemap.xml`.
5. Optional: under **Build watch paths**, include only `site/*` and `docs/*` so app-only commits don't trigger a deploy. `README.md`, the copy scripts and `img/og.svg` are served as well; they are harmless.

If GitHub Pages is not enabled, you can delete `.github/workflows/pages.yml`, or leave it: without Pages turned on, its deploy job fails and nothing else is affected.
