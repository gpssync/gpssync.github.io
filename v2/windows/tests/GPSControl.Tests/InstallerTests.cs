using System.Security.Principal;
using System.Text.Json;
using GPSControl;

namespace GPSControl.Tests;

internal static class InstallerTests
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            checks++;
        }
        void Reject(Action operation, string description)
        {
            try { operation(); }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or JsonException or InvalidOperationException)
            { checks++; return; }
            throw new InvalidOperationException(description);
        }

        WindowsTimeAuthority.ValidateEnvironment("NTP", null, domainJoined: false);
        checks++;
        WindowsTimeAuthority.ValidateEnvironment("NoSync", "NoSync", domainJoined: true);
        checks++;
        Reject(() => WindowsTimeAuthority.ValidateEnvironment("NT5DS", null, domainJoined: true),
            "Automatic setup must not override domain timing.");
        Reject(() => WindowsTimeAuthority.ValidateEnvironment("NTP", "NTP", domainJoined: false),
            "Automatic setup must not override an organization time policy.");
        Reject(() => WindowsTimeAuthority.ValidateEnvironment("unexpected", null, domainJoined: false),
            "Automatic setup must preserve an unrecognized configuration.");
        Check(WindowsTimeAuthority.ShouldRestore("NoSync", null), "Uninstall restores the clock-source setting it owns.");
        Check(!WindowsTimeAuthority.ShouldRestore("NTP", null), "Uninstall retains a time-source setting changed after installation.");
        Check(!WindowsTimeAuthority.ShouldRestore("NoSync", "NT5DS"), "Uninstall respects a newly introduced domain policy.");
        Check(WindowsTimeAuthority.ShouldFinishRestore("NTP", null, new(1, true, "NTP")), "A retried uninstall completes the pending Windows Time reload.");
        Check(!WindowsTimeAuthority.ShouldFinishRestore("NT5DS", null, new(1, true, "NTP")), "A retried uninstall retains a later source change.");
        Check(!WindowsTimeAuthority.ShouldFinishRestore("NTP", "NT5DS", new(1, true, "NTP")), "A retried uninstall retains organization policy.");
        string instanceName = Guid.NewGuid().ToString("N");
        using (var first = new DesktopInstance(instanceName))
        using (var second = new DesktopInstance(instanceName))
        {
            Check(first.IsFirst && !second.IsFirst, "A second launch joins the current user's desktop instance.");
            second.RestoreRequested.Set();
            Check(first.RestoreRequested.WaitOne(1000), "A restore request reaches the first launch even before its window is ready.");
        }

        string directory = Path.Combine(Path.GetTempPath(), "gps-control-installer-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "context.json");
            InstallerService.WriteContext(path);
            var context = InstallerService.ReadContext(path);
            using var identity = WindowsIdentity.GetCurrent();
            Check(context.SubscriberSid == identity.User!.Value, "Setup retains the original desktop user's SID.");
            Check(context.SettingsPath == Path.GetFullPath(MonitorSettings.SettingsPath), "Setup retains the user's actual preferences location.");
            Reject(() => InstallerService.WriteContext(path), "Setup must not overwrite an existing context file.");
        }
        finally { Directory.Delete(directory, recursive: true); }

        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "context.json");
            void InvalidContext(string json, string description)
            {
                File.WriteAllText(path, json);
                Reject(() => InstallerService.ReadContext(path), description);
            }
            InvalidContext("{}", "An incomplete installer context must fail.");
            InvalidContext("{\"subscriberSid\":\"invalid\",\"settingsPath\":\"C:\\\\monitor.json\"}", "A malformed user SID must fail.");
            InvalidContext("{\"subscriberSid\":\"S-1-5-18\",\"settingsPath\":\"C:\\\\monitor.json\"}", "SYSTEM must not be enrolled as the desktop user.");
            using var identity = WindowsIdentity.GetCurrent();
            InvalidContext(JsonSerializer.Serialize(new { subscriberSid = identity.User!.Value, settingsPath = "monitor.json" }),
                "A relative preferences path must fail.");
            InvalidContext(JsonSerializer.Serialize(new { subscriberSid = identity.User!.Value, settingsPath = Path.Combine(directory, "monitor.json"), unknown = true }),
                "Unknown installer context fields must fail.");
            File.WriteAllText(path, new string('x', 16385));
            Reject(() => InstallerService.ReadContext(path), "An oversized context must fail.");
        }
        finally { Directory.Delete(directory, recursive: true); }
        return checks;
    }
}
