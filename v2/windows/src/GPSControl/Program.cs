using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;

namespace GPSControl;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0].StartsWith("--installer-", StringComparison.Ordinal))
        {
            Environment.ExitCode = InstallerService.Run(args);
            return;
        }
        if (args is ["--service-clock-right", var operation] && operation is "Grant" or "Revoke" or "Check")
        {
            try { Environment.ExitCode = ServiceClockPermission.Change(operation == "Check" ? null : operation == "Grant"); }
            catch { Environment.ExitCode = 31; }
            return;
        }
        if (args is ["--service", var sid])
        {
            using var service = new GpsWindowsService(new SecurityIdentifier(sid));
            ServiceBase.Run(service);
            return;
        }

        ApplicationConfiguration.Initialize();
        if (args is ["--service-admin", var action] &&
            action is "Status" or "Install" or "Start" or "Stop" or "Remove")
        {
            var result = ManageService(action);
            MessageBox.Show(result.Output, $"GPS Control Receiver • {action}", MessageBoxButtons.OK,
                result.ExitCode == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Error);
            Environment.ExitCode = result.ExitCode;
            return;
        }
        if (args.Length != 0 && args is not ["--standalone"])
        {
            MessageBox.Show("Use --standalone to use the local receiver after the service stops, or " +
                "--service-admin with Status, Install, Start, Stop or Remove.",
                "GPS Control", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var instance = new DesktopInstance();
        var restoreRequest = instance.RestoreRequested;
        if (!instance.IsFirst)
        {
            AllowSetForegroundWindow(-1);
            restoreRequest.Set();
            return;
        }

        ServiceControllerStatus? serviceStatus;
        try { serviceStatus = GpsWindowsService.InstalledStatus(); }
        catch (InvalidOperationException error)
        {
            MessageBox.Show($"GPS Control could not determine which process owns the receiver. {error.Message}",
                "GPS Control", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (args.Length != 0 && serviceStatus is not null and not ServiceControllerStatus.Stopped)
        {
            MessageBox.Show("Stop the GPS Control Receiver service before starting standalone synchronization.",
                "GPS Control", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var form = new MonitorForm(useService: args.Length == 0 && serviceStatus.HasValue);
        RegisteredWaitHandle? restoreWait = null;
        form.Shown += (_, _) => restoreWait = ThreadPool.RegisterWaitForSingleObject(restoreRequest, (_, _) =>
        {
            try
            {
                if (!form.IsDisposed && form.IsHandleCreated)
                    form.BeginInvoke(form.RestoreWindow);
            }
            catch (InvalidOperationException) { } // The existing window may be finishing shutdown.
        }, null, Timeout.Infinite, executeOnlyOnce: false);
        try { Application.Run(form); }
        finally { restoreWait?.Unregister(null); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);

    internal static (int ExitCode, string Output) ManageService(string action, string? executablePath = null,
        string? viewerSid = null, string? preferencesPath = null, bool installer = false)
    {
        if (action is not ("Status" or "Install" or "Start" or "Stop" or "Remove" or "Prepare" or "Resume"))
            return (87, "Unknown GPS Control service operation.");
        string output;
        int exitCode;
        try
        {
            using var resource = typeof(Program).Assembly.GetManifestResourceStream("GPSControl.ManageService.ps1")
                ?? throw new IOException("The built-in service tool is missing.");
            using var reader = new StreamReader(resource);
            string executable = (executablePath ?? Environment.ProcessPath!).Replace("'", "''", StringComparison.Ordinal);
            string installerOptions = installer ? " -Installer" : "";
            if (viewerSid is not null)
                installerOptions += " -ViewerSid '" + viewerSid.Replace("'", "''", StringComparison.Ordinal) + "'";
            if (preferencesPath is not null)
                installerOptions += " -PreferencesPath '" + preferencesPath.Replace("'", "''", StringComparison.Ordinal) + "'";
            string command = "$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\ntry { & {\n" + reader.ReadToEnd() +
                $"\n}} -Action {action} -Executable '{executable}' -LauncherProcessId {Environment.ProcessId}{installerOptions}\n" +
                "} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }\nexit 0";

            string windowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string systemFolder = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
            var start = new ProcessStartInfo(Path.Combine(windowsFolder, systemFolder, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                         "[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false); & ([scriptblock]::Create([Console]::In.ReadToEnd()))" })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows PowerShell could not start.");
            var standardOutput = process.StandardOutput.ReadToEndAsync();
            var standardError = process.StandardError.ReadToEndAsync();
            process.StandardInput.Write(command);
            process.StandardInput.Close();
            process.WaitForExit();
            exitCode = process.ExitCode;
            string resultText = standardOutput.GetAwaiter().GetResult().Trim();
            string errorText = standardError.GetAwaiter().GetResult().Trim();
            output = exitCode == 0 ? resultText : errorText;
            if (output.Length == 0)
                output = exitCode == 0 && errorText.Length > 0 ? errorText :
                    $"The Windows service command finished with exit code {exitCode}.";
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
        {
            output = error.Message;
            exitCode = 1;
        }

        return (exitCode, output);
    }
}
