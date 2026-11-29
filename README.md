# GPS Control V2 website

The website in `source/` describes automatic GPS system-clock synchronization without internet or network time.

- Windows 2.0.4 x64 and x86 installers include the runtime, license notices and three manuals as DOCX and PDF. Setup installs and starts the GPS Control Receiver service automatically, grants its clock permission and selects GPS as the time source. Upgrade, repair and removal handle the service automatically. The service uses the interval and threshold saved in the app.
- Linux x64 includes automatic clock setting, verification, configurable timing, replay and permission setup. Ubuntu Desktop 24.04 LTS is the first target, with field testing and usage in progress. Full RHEL qualification remains pending.

The publication address is https://gpssync.github.io/. The current packages are Windows 2.0.4 x64/x86 and Linux 2.0.3 x64. They and all six current guide PDFs are included in the website source; checksums are in `source/downloads/SHA256SUMS.txt`. Previous download URLs remain available. Current [Windows source and guides](v2/windows/README.md) are in `v2/windows/`.

Serve `source/` with a local static HTTP server to preview the complete website. The Pages workflow is manual-only; pushing a branch does not publish the site. See [PUBLISHING.md](PUBLISHING.md) for deployment steps and verification.

Windows 2.0.4 allows free personal and business use under its [current V2 license](v2/windows/docs/EULA.txt). Third-party components retain their own licenses and notices. The Delphi 1.x files retained at the repository root have their original [legacy license](EULA.txt).
