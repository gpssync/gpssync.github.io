# GPS Control V2 publication

The primary repository is https://github.com/gpssync/gpssync.github.io and its mirror is https://github.com/tmartindub/gpssync. GitHub Pages deploys only `source/` at https://gpssync.github.io/ through the manual **Publish gpssync GitHub Pages** workflow. A branch push alone does not deploy the website.

The current upgrade is Windows 2.0.4 for x64 and x86, with integrated service installation, startup, permissions, clock-source configuration, upgrade, repair and removal. Linux remains 2.0.3. Current Windows source and guides are under `v2/windows/`; the Delphi 1.x source at the repository root is retained.

Before publication, verify both Windows regression suites, native installer acceptance and cleanup, the included EULA and third-party notices, all six platform guide PDFs and every package checksum. Each package contains its three platform guides in DOCX and PDF. Record the exact package bytes and source revision used by the acceptance run. Preserve previous download and guide URLs.

Review the prepared branch and `PUBLICATION-READY.json`. Fast-forward `main` without overwriting intervening remote work, then push it to both repositories. Publish the Windows release assets to both repositories using that same commit. Run `pages.yml` for the primary repository's `main`, wait for success, and verify the live Home, Linux and Download pages, package bytes and guide hashes. The home page must retain Google Analytics ID `G-VVHCGXXPSZ` exactly once.

Keep a rollback branch for the prior live commit. To revert a deployment, restore its website tree in a new commit, synchronize both repositories and run the Pages workflow again. Do not rewrite published history.

Platform qualification and physical-receiver acceptance remain as stated on the website and in the guides. Installer acceptance without a connected receiver verifies setup and service operation; it does not demonstrate satellite-driven clock accuracy.
