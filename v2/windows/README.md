# GPS Control 2.0.4 for Windows

GPS Control keeps Windows system time synchronized from a VK-172 USB GPS receiver without internet or network time. Windows x64 and x86 synchronize automatically by default. There is no correction-enable checkbox or confirmation for each adjustment.

## Automatic synchronization

Start the application with one recognized VK-172 attached. Automatic detection uses USB vendor/product 1546:01a7 and 9600 baud, 8 data bits, no parity, one stop bit and no flow control. Missing preferences use the defaults automatically. Multiple matching receivers require manual selection.

**Drift threshold (seconds)** defaults to **2.000**. A correction is eligible when the clock is at least two seconds fast or slow. **Sync every (s)** defaults to **60**. The first qualified check occurs after acquisition; subsequent checks follow the interval. Change the values and choose **Save settings**. Desktop intervals range from 1 to 86400 seconds, and thresholds from 0.100 to 60.000 seconds.

The application requires three fresh advancing qualified GPS samples. It rejects invalid, stale, estimated or replayed time and reacquires after a receiver/source change or unrelated clock step. Each attempted correction is followed by an operating-system clock readback. Permission errors and failed verification remain visible and retry automatically at the configured interval. Receiver, USB, serial and scheduling delays remain; no pulse-per-second accuracy is claimed.

## One setup for automatic background operation

Run the x64 or x86 Windows installer, review the license agreement and approve its administrator prompt. Setup includes the runtime, offers a desktop shortcut, adds the Start Menu entry, and installs and starts **GPS Control Receiver** automatically. It grants the dedicated service account its clock-setting permission, configures **Automatic** startup and checks that the service is running before reporting success. Normal installation requires no separate service command or permanently elevated desktop window.

Setup also selects GPS as the Windows time authority without disabling the Windows Time service or changing the timezone. The prior time-source setting is saved and restored on uninstall while the setup change remains in place. An organization-managed time policy must permit GPS timing; setup reports a conflict rather than overriding that policy.

The **GPS Control Receiver** Windows service starts automatically at boot, synchronizes before sign-in and continues after sign-out or when the desktop window closes. It uses a dedicated virtual account, `NT SERVICE\GPSControlReceiver`, with the Change the system time right. It owns the receiver and uses automatic VK-172 detection at 9600 baud. The service uses the synchronization interval and drift threshold saved in the app.

Open GPS Control, change **Sync every (s)** and **Drift threshold (seconds)**, then choose **Save settings**. The running service checks for saved changes once per second and applies valid new values without a restart, reacquiring qualified GPS time before its next correction. The app reports **Service applied** with the accepted interval and threshold after receiving authenticated status. Saving while the service is stopped stores the values for its next start; a saved message alone is not an acknowledgement from the service. Receiver controls remain read-only in service operation, while local-time display stays a per-viewer preference. Saving service timing preserves your standalone COM port, receiver identity and baud-rate choices. After sleep, the service reacquires GPS time using its saved timing preferences.

Shared service timing is stored in `%PROGRAMDATA%\GPS Control Receiver\settings\monitor.json`. The authorized viewer can save it, the service can read it, and administrators and SYSTEM retain full access. Setup preserves valid shared timing. A first installation uses the original desktop account's valid saved timing, or the 60-second/two-second defaults. Setup retains a damaged regular timing file for diagnosis and recovers valid timing automatically. A running service keeps its last accepted values and reports an unreadable or invalid update. Installation and upgrade authorize the original desktop user who ran setup even when another administrator approves it.

Setup places the service application in protected Program Files storage and prepares protected audit/runtime-cache storage. The desktop reads authenticated, output-only status and cannot send privileged clock commands. Service startup is separate from GPS acquisition: **Running** can still mean waiting for a receiver or qualified satellite time.

Run the new installer to upgrade or rerun the current installer to repair. Setup coordinates service stop, replacement and restart, preserving valid timing. Uninstall through Windows Settings; the uninstaller removes the service and revokes its clock right while retaining shared timing and audit records. Ordinary installation, upgrade and removal require no separate service commands. Diagnostic administration and explicit standalone maintenance remain available as described in the Engineering Guide.

Open GPS Control through its desktop or Start Menu shortcut. Launching it again restores the existing control window. **Hide to tray** hides that window; the tray icon or application shortcut brings it back. The window's **X** or tray **Exit** closes the desktop view while the installed service continues synchronizing. No desktop window or sign-in startup task is needed for background synchronization.

## Replay and local records

**Replay sample** uses bundled synthetic data; **Replay NMEA** opens a recording. Replay never sets the clock. **Return to live** reconnects and reacquires qualified live time automatically. The window stays responsive during Save settings and source changes; source controls wait for an operation already underway, while Exit remains available. Wait for replay to become active before treating the display as a recording. Sleep and resume retain the selected recording source; playback may restart, and Return to live is required to select live timing. Closing allows up to eight seconds to drain current work before exiting.

Preferences are in `%LOCALAPPDATA%\GPS Control\2.0\monitor.json`. Desktop clock-attempt records are beside them in `clock-corrections.log`; service records are under `%PROGRAMDATA%\GPS Control Receiver`. The audit includes offset, requested UTC, readback and result, with one rotated file. If an audit entry cannot be saved, the synchronization status reports that problem, including when the desktop is displaying service status. Raw NMEA and coordinate history are not recorded. UTC/local display is formatting only.

## Build and delivery

Use the .NET 10 SDK and edit MonitorForm in the Windows Forms Designer. Controls and layout remain designer-editable.

```powershell
dotnet build GPSControl.slnx -c Release
dotnet run --project tests/GPSControl.Tests -c Release
```

Ordinary tests use injected clocks and must not set the host clock. Validate both actual installer architectures through clean installation, upgrade, repair and uninstall, including service startup, original-user status access, saved timing, permission cleanup and repeated-launch restoration. The [Engineering Guide](docs/pdf/GPS-Control-2.0.4-Engineering-Guide.pdf) describes validation and remaining physical-receiver acceptance.

`tools/build-package.ps1` uses the Inno Setup recipe to create a self-contained Windows installer and standalone EXE. Use `-RuntimeIdentifier win-x64` or `win-x86`; use a fresh `-OutputRoot` for staged rebuilds. Both packages include the license agreement and all three guides in DOCX and PDF. See the [documentation index](docs/README.md). The website source is in [the repository source directory](../../source/); the published site is [gpssync.github.io](https://gpssync.github.io/). Windows packages are version 2.0.4; the Linux package remains version 2.0.3.
