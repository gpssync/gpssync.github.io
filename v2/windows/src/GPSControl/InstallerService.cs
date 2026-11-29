using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace GPSControl;

internal static class InstallerService
{
    internal sealed record UserContext(
        [property: JsonPropertyName("subscriberSid")] string SubscriberSid,
        [property: JsonPropertyName("settingsPath")] string SettingsPath);

    public static int Run(string[] args)
    {
        try
        {
            if (args is ["--installer-context", var destination])
            {
                WriteContext(destination);
                return 0;
            }
            if (args is ["--installer-legacy-cleanup", var legacyContextPath])
            {
                var context = ReadContext(legacyContextPath);
                ValidateInteractiveContext(context);
                CleanupLegacyInstallation(context);
                return 0;
            }
            if (args is ["--installer-service", "Install", var contextPath])
            {
                var context = ReadContext(contextPath);
                ValidateInteractiveContext(context);
                return InstallService(context);
            }
            if (args is ["--installer-service", var action] && action is "Prepare" or "Remove" or "Resume")
            {
                if (action is "Prepare" or "Remove") CloseDesktopInstances();
                int result = RunService(action, null);
                if (result == 0 && action == "Remove") WindowsTimeAuthority.Restore();
                return result;
            }
            Console.Error.WriteLine("Invalid GPS Control installer command.");
            return 87;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or Win32Exception or System.Security.SecurityException or
            TimeoutException or COMException or IdentityNotMappedException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static int InstallService(UserContext context)
    {
        int prepared = RunService("Prepare", null); // Validate the existing registration before touching Windows Time.
        if (prepared != 0) return prepared;
        WindowsTimeAuthority.Change? clockChange = null;
        try
        {
            clockChange = WindowsTimeAuthority.Configure();
            int result = RunService("Install", context);
            if (result != 0)
            {
                try { if (clockChange is not null) WindowsTimeAuthority.Rollback(clockChange); }
                finally { RunService("Resume", null); }
            }
            return result;
        }
        catch
        {
            try { if (clockChange is not null) WindowsTimeAuthority.Rollback(clockChange); }
            finally { RunService("Resume", null); }
            throw;
        }
    }

    private static int RunService(string action, UserContext? context)
    {
        var result = Program.ManageService(action, viewerSid: context?.SubscriberSid,
            preferencesPath: context?.SettingsPath, installer: true);
        if (result.Output.Length > 0)
        {
            if (result.ExitCode == 0) Console.WriteLine(result.Output);
            else Console.Error.WriteLine(result.Output);
        }
        return result.ExitCode;
    }

    internal static void WriteContext(string destination)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("The installing user could not be identified.");
        var context = new UserContext(sid, Path.GetFullPath(MonitorSettings.SettingsPath));
        string user = ReadSessionText(5); // WTSUserName belongs to the desktop session, even after alternate-admin UAC.
        string domain = ReadSessionText(7); // WTSDomainName
        if (user.Length > 0)
        {
            var subscriber = (SecurityIdentifier)new NTAccount(domain.Length > 0 ? domain + "\\" + user : user)
                .Translate(typeof(SecurityIdentifier));
            if (subscriber.Value != sid)
                context = new(subscriber.Value, FindInteractiveSettings(subscriber.Value));
        }
        using var file = new FileStream(Path.GetFullPath(destination), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, context);
        file.Flush(flushToDisk: true);
    }

    private static string ReadSessionText(int information)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, Process.GetCurrentProcess().SessionId, information, out var buffer, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The desktop user could not be identified for setup.");
        try { return Marshal.PtrToStringUni(buffer) ?? ""; }
        finally { if (buffer != IntPtr.Zero) WTSFreeMemory(buffer); }
    }

    private static string FindInteractiveSettings(string sid) => Path.GetFullPath(Path.Combine(
        FindUserFolder(sid, "Local AppData", Path.Combine("AppData", "Local")), "GPS Control", "2.0", "monitor.json"));

    private static string FindUserFolder(string sid, string folderName, string defaultRelative)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
            Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
        using var profile = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
        string profilePath = profile?.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string
            ?? throw new InvalidDataException("The desktop user's profile could not be located.");
        profilePath = Environment.ExpandEnvironmentVariables(profilePath);
        using var folders = Registry.Users.OpenSubKey(sid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
        string local = folders?.GetValue(folderName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string
            ?? Path.Combine(profilePath, defaultRelative);
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = profilePath,
            ["HOMEDRIVE"] = Path.GetPathRoot(profilePath)?.TrimEnd('\\') ?? "",
            ["HOMEPATH"] = profilePath[(Path.GetPathRoot(profilePath)?.Length ?? 0)..].Insert(0, "\\"),
            ["SystemDrive"] = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:",
            ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["ProgramData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };
        foreach (string key in new[] { @"\Environment", @"\Volatile Environment" })
        {
            using var environment = Registry.Users.OpenSubKey(sid + key);
            if (environment is null) continue;
            foreach (string name in environment.GetValueNames())
                if (environment.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value)
                    variables[name] = value;
        }
        for (int attempt = 0; attempt < 8 && local.Contains('%'); attempt++)
            local = System.Text.RegularExpressions.Regex.Replace(local, "%([^%]+)%", match =>
                variables.TryGetValue(match.Groups[1].Value, out string? value) ? value : match.Value);
        if (local.Contains('%') || !Path.IsPathFullyQualified(local))
            throw new InvalidDataException("The desktop user's application-data folder could not be resolved safely.");
        return Path.GetFullPath(local);
    }

    private static void ValidateInteractiveContext(UserContext context)
    {
        string user = ReadSessionText(5);
        string domain = ReadSessionText(7);
        if (user.Length == 0)
            throw new InvalidDataException("Setup could not identify its desktop user.");
        var sid = (SecurityIdentifier)new NTAccount(domain.Length > 0 ? domain + "\\" + user : user)
            .Translate(typeof(SecurityIdentifier));
        if (sid.Value != context.SubscriberSid ||
            !string.Equals(FindInteractiveSettings(sid.Value), context.SettingsPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The installer user context does not match the desktop user and preferences folder.");
    }

    internal static UserContext ReadContext(string path)
    {
        var info = new FileInfo(Path.GetFullPath(path));
        if (!info.Exists || info.Length is <= 0 or > 16384 ||
            (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("The installer user context is not a regular bounded file.");
        using var stream = info.OpenRead();
        var context = JsonSerializer.Deserialize<UserContext>(stream, new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new InvalidDataException("The installer user context is empty.");
        if (string.IsNullOrWhiteSpace(context.SubscriberSid) || string.IsNullOrWhiteSpace(context.SettingsPath))
            throw new InvalidDataException("The installer user context is incomplete.");
        var sid = new SecurityIdentifier(context.SubscriberSid);
        if (sid.Value != context.SubscriberSid || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
            sid.IsWellKnown(WellKnownSidType.LocalServiceSid) || sid.IsWellKnown(WellKnownSidType.NetworkServiceSid))
            throw new InvalidDataException("Setup must be started by the desktop user who will use GPS Control.");
        string settings = Path.GetFullPath(context.SettingsPath);
        if (!Path.IsPathFullyQualified(context.SettingsPath) ||
            !string.Equals(Path.GetFileName(settings), "monitor.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The installer preferences path is invalid.");
        return context with { SettingsPath = settings };
    }

    private static void CloseDesktopInstances()
    {
        int session = Process.GetCurrentProcess().SessionId;
        var desktops = new List<Process>();
        try
        {
            foreach (var process in Process.GetProcessesByName("GPSControl"))
            {
                bool keep = false;
                try
                {
                    if (process.Id != Environment.ProcessId && process.SessionId == session)
                    {
                        string? executable = GetProcessImagePath(process.Id);
                        if (executable is not null && FileVersionInfo.GetVersionInfo(executable).ProductName == "GPS Control")
                        {
                            desktops.Add(process);
                            keep = true;
                        }
                    }
                }
                catch (InvalidOperationException) { }
                finally { if (!keep) process.Dispose(); }
            }
            if (desktops.Count == 0) return;
            var ids = desktops.Select(process => (uint)process.Id).ToHashSet();
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out uint id);
                if (ids.Contains(id))
                {
                    var title = new System.Text.StringBuilder(256);
                    GetWindowText(window, title, title.Capacity);
                    if (title.ToString().StartsWith("GPS Control", StringComparison.Ordinal))
                        PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE also reaches hidden old-release forms.
                }
                return true;
            }, IntPtr.Zero);
            long until = Environment.TickCount64 + 12000;
            foreach (var process in desktops)
            {
                int remaining = (int)Math.Max(0, until - Environment.TickCount64);
                if (!process.WaitForExit(remaining))
                    throw new InvalidOperationException("GPS Control could not finish closing. Setup has stopped without replacing its files.");
            }
        }
        finally { foreach (var process in desktops) process.Dispose(); }
    }

    internal static string? GetProcessImagePath(int processId)
    {
        using var process = OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION works across x86/x64.
        if (process.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 87) return null; // The process exited between enumeration and the query.
            throw new Win32Exception(error);
        }
        var path = new System.Text.StringBuilder(32768);
        int capacity = path.Capacity;
        if (!QueryFullProcessImageName(process, 0, path, ref capacity))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return path.ToString();
    }

    private static void CleanupLegacyInstallation(UserContext context)
    {
        string legacyFolder = Path.GetFullPath(Path.Combine(FindUserFolder(context.SubscriberSid, "Local AppData",
            Path.Combine("AppData", "Local")), "Programs", "GPS Control 2.0"));
        string legacyExe = Path.Combine(legacyFolder, "GPSControl.exe");
        if (string.Equals(Path.GetFullPath(Environment.ProcessPath!), legacyExe, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Legacy cleanup must run from the newly installed release.");
        string keyPath = context.SubscriberSid + @"\Software\Microsoft\Windows\CurrentVersion\Uninstall\PackageStudioPro_GPS Control";
        string expectedUninstall = $"\"{Path.Combine(legacyFolder, ".package-studio", "WipRuntime.exe")}\" " +
            $"\"{Path.Combine(legacyFolder, ".package-studio", "uninstall.wiproj")}\" --uninstall";
        var registrations = new List<RegistryView>();
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            if (view == RegistryView.Registry64 && !Environment.Is64BitOperatingSystem) continue;
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.Users, view);
            using (var key = hive.OpenSubKey(keyPath))
            {
                if (key is null) continue;
                if (key.GetValue("DisplayName") as string != "GPS Control" ||
                    !string.Equals(key.GetValue("InstallLocation") as string, legacyFolder, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(key.GetValue("UninstallString") as string, expectedUninstall, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("An unexpected legacy registration was preserved.");
            }
            registrations.Add(view);
        }
        if (registrations.Count == 0) return;
        if (!IsRegularLegacyPath(legacyFolder, legacyFolder))
            throw new InvalidDataException("The unexpected linked legacy folder was preserved.");
        if (File.Exists(legacyExe) && (!IsRegularLegacyPath(legacyExe, legacyFolder) ||
            FileVersionInfo.GetVersionInfo(legacyExe).ProductName != "GPS Control"))
            throw new InvalidDataException("An unexpected file in the legacy application folder was preserved.");
        string[] shortcutFolders = { FindUserFolder(context.SubscriberSid, "Desktop", "Desktop"),
            FindUserFolder(context.SubscriberSid, "Programs", Path.Combine("AppData", "Roaming", "Microsoft", "Windows", "Start Menu", "Programs")) };
        if (shortcutFolders.Any(folder => !IsRegularLegacyPath(folder, folder)))
            throw new InvalidDataException("An unexpected linked legacy shortcut folder was preserved.");
        foreach (string folder in shortcutFolders)
            DeleteMatchingShortcut(Path.Combine(folder, "GPS Control 2.0.lnk"), legacyExe);
        var knownFiles = new List<string> { "GPSControl.exe", "PackageStudioPro.install-manifest",
            @".package-studio\WipRuntime.exe", @".package-studio\uninstall.wiproj" };
        foreach (string version in new[] { "2.0.0", "2.0.1", "2.0.2", "2.0.3" })
            foreach (string guide in new[] { "User-Guide", "Engineering-Guide", "Quick-Start-Guide" })
                foreach (var format in new[] { ("guides", "docx"), ("pdf", "pdf") })
                    knownFiles.Add($"docs\\{format.Item1}\\GPS-Control-{version}-{guide}.{format.Item2}");
        foreach (string relative in knownFiles)
        {
            string path = Path.Combine(legacyFolder, relative);
            if (File.Exists(path) && IsRegularLegacyPath(path, legacyFolder)) File.Delete(path);
        }
        foreach (string relative in new[] { @"docs\guides", @"docs\pdf", "docs", ".package-studio", "" })
        {
            string path = Path.Combine(legacyFolder, relative);
            if (Directory.Exists(path) && IsRegularLegacyPath(path, legacyFolder) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
        // Keep the old registration until cleanup finishes so an interrupted migration can be retried.
        foreach (var view in registrations)
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.Users, view);
            hive.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
    }

    internal static bool IsRegularLegacyPath(string path, string root)
    {
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (!string.Equals(fullPath.TrimEnd(Path.DirectorySeparatorChar), fullRoot, StringComparison.OrdinalIgnoreCase) &&
            !fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        // Programs or a known-folder ancestor can be a junction even when the application leaf is ordinary.
        for (string? current = fullPath; current is not null; current = Path.GetDirectoryName(current))
        {
            try { if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false; }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return true;
    }

    private static void DeleteMatchingShortcut(string path, string expectedTarget)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
        object? shellObject = null, shortcutObject = null;
        try
        {
            shellObject = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            dynamic shell = shellObject!;
            shortcutObject = shell.CreateShortcut(path);
            dynamic shortcut = shortcutObject;
            string target = shortcut.TargetPath;
            if (string.Equals(Path.GetFullPath(target), expectedTarget, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
        }
        finally
        {
            if (shortcutObject is not null) Marshal.FinalReleaseComObject(shortcutObject);
            if (shellObject is not null) Marshal.FinalReleaseComObject(shellObject);
        }
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, System.Text.StringBuilder path, ref int length);
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int information, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int capacity);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
