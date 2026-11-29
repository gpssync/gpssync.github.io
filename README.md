# GPS Control V2 website

The website in `source/` describes automatic GPS system-clock synchronization without internet or network time.

- Windows x64 and x86 installers include the runtime and three manuals as DOCX and PDF. The Windows service supports unattended synchronization using the interval and threshold saved in the app.
- Linux x64 includes automatic clock setting, verification, configurable timing, replay and permission setup. Ubuntu Desktop 24.04 LTS is the first target, with field testing and usage in progress. Full RHEL qualification remains pending.

The publication address is https://gpssync.github.io/. The three current packages and six guide PDFs are included in the website source; checksums are in `source/downloads/SHA256SUMS.txt`. Previous download URLs remain available.

Serve `source/` with a local static HTTP server to preview the complete website. The Pages workflow is manual-only; pushing a branch does not publish the site. See [PUBLISHING.md](PUBLISHING.md) for deployment steps and verification.

Use and distribution remain governed by [EULA.txt](EULA.txt).
