using System.IO.Ports;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GPSControl;

internal sealed record ReceiverPort(string Name, string? DeviceId, bool IsVk172)
{
    public override string ToString() => IsVk172 ? $"{Name} (VK-172)" : Name;
}

internal sealed record SerialReceivers(IReadOnlyList<ReceiverPort> Ports, string? DiscoveryError)
{
    public static readonly SerialReceivers Empty = new([], null);

    public static SerialReceivers Discover()
    {
        var ports = new Dictionary<string, ReceiverPort>(StringComparer.OrdinalIgnoreCase);
        string? discoveryError = null;
        try
        {
            foreach (string name in SerialPort.GetPortNames().Where(MonitorSettings.IsComPort))
                ports[name] = new(name, null, false);

            if (ports.Count == 0)
                return Empty;

            using var search = new ManagementObjectSearcher(
                new ManagementScope(@"\\.\root\cimv2"),
                new ObjectQuery("SELECT Name, PNPDeviceID, HardwareID, Present FROM Win32_PnPEntity WHERE PNPClass = 'Ports'"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), Rewindable = false });
            using var devices = search.Get();
            foreach (ManagementBaseObject device in devices)
            {
                using (device)
                {
                    if (device["Present"] is not true || device["PNPDeviceID"] is not string deviceId)
                        continue;

                    using var portKey = Registry.LocalMachine.OpenSubKey(
                        @"SYSTEM\CurrentControlSet\Enum\" + deviceId + @"\Device Parameters");
                    string? portName = portKey?.GetValue("PortName") as string;
                    if (portName is null && device["Name"] is string name)
                        portName = Regex.Match(name, @"\((COM[0-9]+)\)\s*$", RegexOptions.IgnoreCase).Groups[1].Value;
                    if (string.IsNullOrEmpty(portName) || !ports.TryGetValue(portName, out var port))
                        continue;

                    bool isVk172 = IsVk172Id(deviceId) || device["HardwareID"] is string[] ids && ids.Any(IsVk172Id);
                    if (port.DeviceId is null || isVk172)
                        ports[portName] = new(port.Name, deviceId, isVk172);
                }
            }
        }
        catch (Exception error) when (error is ManagementException or COMException or UnauthorizedAccessException or
            System.Security.SecurityException or IOException)
        {
            discoveryError = error.Message;
        }
        return new(ports.Values.OrderBy(port => port.Name.Length)
            .ThenBy(port => port.Name, StringComparer.OrdinalIgnoreCase).ToArray(), discoveryError);
    }

    public static bool IsVk172Id(string id)
    {
        const string prefix = @"USB\VID_1546&PID_01A7";
        return id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            (id.Length == prefix.Length || id[prefix.Length] is '\\' or '&');
    }

    public (ReceiverPort? Port, string Message) Select(MonitorSettings settings)
    {
        if (settings.AutomaticPort)
        {
            if (DiscoveryError is not null)
                return (null, "Automatic detection failed: " + DiscoveryError);
            var matches = Ports.Where(port => port.IsVk172).Take(2).ToArray();
            return matches.Length switch
            {
                0 => (null, "Waiting for a VK-172 USB receiver"),
                1 => (matches[0], ""),
                _ => (null, "Multiple VK-172 receivers found. Select a COM port manually.")
            };
        }

        var selected = Ports.FirstOrDefault(port => string.Equals(port.Name, settings.Port,
            StringComparison.OrdinalIgnoreCase));
        if (selected is null)
            return (null, $"{settings.Port} is unavailable");
        if (settings.DeviceId is not null && !string.Equals(selected.DeviceId, settings.DeviceId,
            StringComparison.OrdinalIgnoreCase))
            return (null, $"{settings.Port} no longer identifies the saved receiver. Check the port and save again.");
        return (selected, "");
    }
}
