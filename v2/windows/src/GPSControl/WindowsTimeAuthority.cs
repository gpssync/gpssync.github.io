using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace GPSControl;

internal static class WindowsTimeAuthority
{
    private const string Parameters = @"SYSTEM\CurrentControlSet\Services\W32Time\Parameters";
    private const string Policy = @"SOFTWARE\Policies\Microsoft\W32Time\Parameters";
    private static string StateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GPS Control Receiver", "installer");
    private static string StatePath => Path.Combine(StateDirectory, "windows-time.json");
    internal sealed record PreviousConfiguration(int Schema, bool HadType, string? Type);
    internal sealed record Change(bool Changed, bool CreatedOwnership, PreviousConfiguration Previous);

    internal static Change Configure()
    {
        RequireAdministrator();
        using var machine = OpenMachine();
        using var parameters = machine.OpenSubKey(Parameters, writable: true)
            ?? throw new InvalidOperationException("Windows Time configuration is unavailable. Setup cannot select GPS as the clock source.");
        string? before = ReadType(parameters);
        string? policy = ReadPolicy(machine);
        ValidateEnvironment(before, policy, IsDomainJoined());
        bool alreadyOwned = File.Exists(StatePath);
        if (alreadyOwned) ReadState();
        var previous = new PreviousConfiguration(1, before is not null, before);
        if (string.Equals(before, "NoSync", StringComparison.OrdinalIgnoreCase)) return new(false, false, previous);

        bool newOwnership = !alreadyOwned;
        if (newOwnership) WriteState(new(1, before is not null, before));
        try
        {
            parameters.SetValue("Type", "NoSync", RegistryValueKind.String);
            parameters.Flush();
            RefreshRunningWindowsTime();
            if (!string.Equals(ReadType(parameters), "NoSync", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Windows did not retain the GPS clock-source setting.");
            return new(true, newOwnership, previous);
        }
        catch (Exception setupError)
        {
            try
            {
                RestoreValue(parameters, before is not null, before);
                RefreshRunningWindowsTime();
                if (newOwnership) DeleteState();
            }
            catch (Exception rollbackError)
            {
                throw new InvalidOperationException("GPS clock-source setup failed and its previous Windows Time setting could not be restored.",
                    new AggregateException(setupError, rollbackError));
            }
            throw;
        }
    }

    internal static void Rollback(Change change)
    {
        if (!change.Changed) return;
        RequireAdministrator();
        ReadState();
        using var machine = OpenMachine();
        using var parameters = machine.OpenSubKey(Parameters, writable: true)
            ?? throw new InvalidOperationException("Windows Time configuration is unavailable; its rollback record has been retained.");
        if (ShouldRestore(ReadType(parameters), ReadPolicy(machine)))
        {
            RestoreValue(parameters, change.Previous.HadType, change.Previous.Type);
            RefreshRunningWindowsTime();
        }
        if (change.CreatedOwnership) DeleteState();
    }

    internal static void Restore()
    {
        RequireAdministrator();
        if (!File.Exists(StatePath)) return;
        var previous = ReadState();
        using var machine = OpenMachine();
        using var parameters = machine.OpenSubKey(Parameters, writable: true)
            ?? throw new InvalidOperationException("Windows Time configuration is unavailable; the saved clock-source setting has been retained.");
        string? currentType = ReadType(parameters);
        string? policyType = ReadPolicy(machine);
        bool restoreValue = ShouldRestore(currentType, policyType);
        // A prior uninstall may have saved the old value before a runtime reload failed.
        bool finishReload = ShouldFinishRestore(currentType, policyType, previous);
        if (restoreValue || finishReload)
        {
            if (restoreValue) RestoreValue(parameters, previous.HadType, previous.Type);
            RefreshRunningWindowsTime();
        }
        DeleteState();
    }

    internal static void ValidateEnvironment(string? localType, string? policyType, bool domainJoined)
    {
        if (!ValidType(localType) || !ValidType(policyType))
            throw new InvalidDataException("Windows has an unrecognized time-source configuration. Setup has left it unchanged.");
        if (policyType is not null && !string.Equals(policyType, "NoSync", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("An organization policy manages network time on this computer. GPS Control cannot select GPS while that policy is active.");
        if (domainJoined && !string.Equals(policyType ?? localType, "NoSync", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This domain computer uses a managed time source. Its administrator must authorize GPS timing through the organization policy before installation.");
    }

    internal static bool ShouldRestore(string? localType, string? policyType) =>
        string.Equals(localType, "NoSync", StringComparison.OrdinalIgnoreCase) &&
        (policyType is null || string.Equals(policyType, "NoSync", StringComparison.OrdinalIgnoreCase));

    internal static bool ShouldFinishRestore(string? localType, string? policyType, PreviousConfiguration previous) =>
        (policyType is null || string.Equals(policyType, "NoSync", StringComparison.OrdinalIgnoreCase)) &&
        string.Equals(localType, previous.HadType ? previous.Type : null, StringComparison.OrdinalIgnoreCase);

    private static bool ValidType(string? type) => type is null || new[] { "NoSync", "NTP", "NT5DS", "AllSync" }
        .Contains(type, StringComparer.OrdinalIgnoreCase);

    private static RegistryKey OpenMachine() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
        Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);

    private static string? ReadPolicy(RegistryKey machine)
    {
        using var policy = machine.OpenSubKey(Policy);
        return policy is null ? null : ReadType(policy);
    }

    private static string? ReadType(RegistryKey key)
    {
        object? value = key.GetValue("Type", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return null;
        if (value is not string text || key.GetValueKind("Type") != RegistryValueKind.String)
            throw new InvalidDataException("The Windows Time source setting is not a valid text value.");
        return text;
    }

    private static void RestoreValue(RegistryKey key, bool hadType, string? type)
    {
        if (hadType) key.SetValue("Type", type!, RegistryValueKind.String);
        else key.DeleteValue("Type", throwOnMissingValue: false);
        key.Flush();
    }

    private static void RequireAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Windows administrator approval is required for automatic GPS Control setup.");
    }

    private static void CheckDirectory(string directory)
    {
        if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The GPS Control installer settings directory is a linked directory.");
    }

    private static void WriteState(PreviousConfiguration previous)
    {
        CheckDirectory(Path.GetDirectoryName(StateDirectory)!);
        CheckDirectory(StateDirectory);
        Directory.CreateDirectory(StateDirectory);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.SetOwner(administrators);
        foreach (var sid in new[] { administrators, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(StateDirectory).SetAccessControl(security);
        string pending = StatePath + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, previous);
                stream.Flush(flushToDisk: true);
            }
            var fileSecurity = new FileSecurity();
            fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            fileSecurity.SetOwner(administrators);
            foreach (var sid in new[] { administrators, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                fileSecurity.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(pending).SetAccessControl(fileSecurity);
            File.Move(pending, StatePath, overwrite: false);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private static PreviousConfiguration ReadState()
    {
        CheckDirectory(Path.GetDirectoryName(StateDirectory)!);
        CheckDirectory(StateDirectory);
        var file = new FileInfo(StatePath);
        if (!file.Exists || file.Length is <= 0 or > 4096 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The saved Windows Time configuration is invalid; setup has left it unchanged.");
        ValidateStateSecurity(new DirectoryInfo(StateDirectory).GetAccessControl());
        ValidateStateSecurity(file.GetAccessControl());
        using var stream = file.OpenRead();
        var value = JsonSerializer.Deserialize<PreviousConfiguration>(stream);
        if (value is null || value.Schema != 1 || value.HadType != (value.Type is not null) || !ValidType(value.Type))
            throw new InvalidDataException("The saved Windows Time configuration cannot be restored safely.");
        return value;
    }

    private static void ValidateStateSecurity(FileSystemSecurity security)
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var owner = security.GetOwner(typeof(SecurityIdentifier));
        if (!security.AreAccessRulesProtected || (owner != administrators && owner != system))
            throw new InvalidDataException("The saved Windows Time configuration is not protected by an administrator.");
        const FileSystemRights mutations = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & mutations) != 0 &&
                rule.IdentityReference != administrators && rule.IdentityReference != system)
                throw new InvalidDataException("The saved Windows Time configuration permits changes by an untrusted account.");
    }

    private static void DeleteState()
    {
        File.Delete(StatePath);
        if (Directory.Exists(StateDirectory) && !Directory.EnumerateFileSystemEntries(StateDirectory).Any())
            Directory.Delete(StateDirectory);
    }

    private static void RefreshRunningWindowsTime()
    {
        using var service = new System.ServiceProcess.ServiceController("W32Time");
        if (service.Status != System.ServiceProcess.ServiceControllerStatus.Running) return;
        string system = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), system, "w32tm.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("/config");
        start.ArgumentList.Add("/update");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows Time could not reload its configuration.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            process.Kill();
            throw new TimeoutException("Windows Time did not reload its configuration before the setup deadline.");
        }
        string detail = output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new InvalidOperationException("Windows Time could not select the clock source. " + detail.Trim());
    }

    private static bool IsDomainJoined()
    {
        int result = NetGetJoinInformation(null, out var name, out int status);
        try
        {
            if (result != 0) throw new Win32Exception(result, "Windows domain membership could not be checked.");
            return status == 3;
        }
        finally { if (name != IntPtr.Zero) NetApiBufferFree(name); }
    }

    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);
    [DllImport("Netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
