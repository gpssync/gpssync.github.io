# GPS Control V2 publication preparation

Prepared branch: `codex/v2-website-publication`.

Primary repository: https://github.com/gpssync/gpssync.github.io

Mirror: https://github.com/tmartindub/gpssync

The GitHub Pages workflow deploys only `source/` and has only a `workflow_dispatch` trigger. Uploading this branch does not change the live website. The live site remains at https://gpssync.github.io/ until a deployment is deliberately started.

## Prepared content

The branch includes the approved V2 home page and Linux support panel, Linux information, downloads, screenshots, the original world-and-satellites graphic, translation support and six guide PDFs. All three version 2.0.3 packages are in `source/downloads/`; `SHA256SUMS.txt` records their checksums. Each package also includes all three platform manuals in DOCX and PDF.

Production metadata includes canonical URLs and a sitemap entry for Linux. The existing Google verification file, robots policy, `.nojekyll` and previous download URLs are preserved. The fallback page uses root-relative navigation and assets.

## Final deployment

1. Review the prepared branch and verify `source/downloads/SHA256SUMS.txt` against the three packages.
2. Merge the prepared branch into the primary repository's current `main`, resolving any intervening changes without overwriting remote work. Keep the mirror synchronized.
3. Run **Publish gpssync GitHub Pages** (`pages.yml`) manually for `main` in the primary repository.
4. Wait for the deployment to succeed, then verify HTTPS, Home, Linux, Download, all package and guide links, translation and narrow-screen layout at https://gpssync.github.io/.

No deployment is started by these preparation steps. The application field-testing and qualification statements on the website remain applicable.
