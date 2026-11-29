GPS Control Windows 2.0.4 makes installation a complete setup for automatic GPS time synchronization, including computers without an internet or network connection.

- Setup installs and starts **GPS Control Receiver** automatically, sets it to start with Windows, and grants its dedicated service account the permission needed to adjust the clock. Its service name is `GPSControlReceiver`. Synchronization continues when the control window is closed and when no user is signed in.
- The service uses the synchronization interval and drift threshold saved in the app. Valid settings are preserved through upgrades and repairs. New installations start with a 60-second interval and a 2-second threshold.
- Setup configures Windows time-source ownership so competing network time updates do not undo GPS corrections. Organization-managed time policies are checked before changes are made.
- A desktop shortcut is selected by default, alongside the Start menu shortcut. Opening the app again restores its existing control window, including a window hidden in the tray.
- The installer includes an EULA permitting **free personal and business use**, plus the updated Quick Start, User and Engineering Guides in PDF and editable DOCX formats.
- Repair restores missing or damaged installation files and service permissions. Uninstall removes the service and its clock-setting permission, preserves saved preferences, and restores the prior Windows time-source setting when GPS Control still owns that setting.

Choose **win-x64** for 64-bit Windows or **win-x86** for 32-bit Windows. Install the new package over the existing version to upgrade.

Linux remains at version **2.0.3**; this release updates the Windows packages.

Validation: both Windows architectures passed 286 automated checks each. Native installer acceptance passed all 205 checks, covering fresh x64 and x86 installation, migration from 2.0.3, repair, failed-upgrade rollback, an upgrade from a running x64 app to x86, saved timing and clock-permission recovery, complete removal, and restoration of prior test-system state. Installer and guide hashes were verified against their package manifests. No physical GPS receiver correction or actual operating-system reboot is claimed by these tests.

The attached SHA-256 checksum file covers both installers, their payload manifests, the EULA and all six Windows guide files.

Testing status — November 29, 2026: **Completed** for Windows x64 and x86 2.0.4 and Linux x64 2.0.3. Field usage and feedback continue.
