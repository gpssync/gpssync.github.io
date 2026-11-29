# GPS Control Windows documentation

Last changed: November 29, 2026. Windows application version 2.0.4.

These guides describe automatic GPS system-clock synchronization, installation, permissions, verification, replay, troubleshooting and maintenance. The desktop default is a two-second drift threshold and a 60-second check interval.

| Guide | Purpose | DOCX | PDF |
| --- | --- | --- | --- |
| Quick Start Guide | Initial setup and verification | [Editable](guides/GPS-Control-2.0.4-Quick-Start-Guide.docx) | [Read](pdf/GPS-Control-2.0.4-Quick-Start-Guide.pdf) |
| User Guide | Controls, permissions, operation and troubleshooting | [Editable](guides/GPS-Control-2.0.4-User-Guide.docx) | [Read](pdf/GPS-Control-2.0.4-User-Guide.pdf) |
| Engineering Guide | Source contracts, automatic scheduling, native clock access, testing and packaging | [Editable](guides/GPS-Control-2.0.4-Engineering-Guide.docx) | [Read](pdf/GPS-Control-2.0.4-Engineering-Guide.pdf) |

Each guide has a title page, last-changed date, page numbers and a populated, updateable table of contents. Edit the DOCX in LibreOffice Writer, update all indexes and tables, save it, export the matching PDF and inspect the rendered pages. All six guide files are included in the platform package.

Windows setup installs and starts **GPS Control Receiver**, configures Automatic startup and its clock-setting permission, selects GPS as the time authority, and verifies service Running before reporting success. The desktop-shortcut option and license agreement are included. Upgrades, repair and uninstall coordinate the service automatically and preserve valid timing. Installation and upgrade authorize the original desktop user who ran setup even when another administrator approves it. No separate service command or permanently elevated desktop window is needed for normal use. Setup reports a conflicting organization time policy clearly.

Change the interval and threshold in the app and choose **Save settings**; the running service applies valid values without a restart and keeps them for later boots and resume from sleep. **Service applied** confirms the accepted values. The desktop or Start Menu shortcut restores an already open control window. Hide to tray hides that view, and closing it leaves the synchronization service running. Service Running and qualified GPS acquisition are separate statuses. The guides cover setup recovery, replay, saved timing, audit records and remaining live-receiver qualification.

See the Engineering Guide for validation scope and remaining live-receiver acceptance. The published download page provides the current Windows and Linux packages.
