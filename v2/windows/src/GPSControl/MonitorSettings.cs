using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GPSControl;

internal sealed record MonitorSettings(
    int SchemaVersion, bool AutomaticPort, string? Port, string? DeviceId, int Baud, bool DisplayLocal, int SyncIntervalSeconds = 60, int DriftThresholdMilliseconds = 2000)
{
    public static readonly MonitorSettings Defaults = new(1, true, null, null, 9600, false);

    [JsonIgnore]
    public bool IsValid => SchemaVersion == 1 && Baud is >= 1200 and <= 115200 &&
        SyncIntervalSeconds is >= 1 and <= 86400 && DriftThresholdMilliseconds is >= 100 and <= 60000 &&
        (AutomaticPort ? Port is null && DeviceId is null : Port is not null && IsComPort(Port));

    public static bool IsComPort(string port) =>
        Regex.IsMatch(port, @"\ACOM[1-9][0-9]{0,8}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GPS Control", "2.0", "monitor.json");

    public static string ServiceSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "GPS Control Receiver", "settings", "monitor.json");

    [JsonIgnore]
    public MonitorSettings ServiceTiming => Defaults with
    {
        SyncIntervalSeconds = SyncIntervalSeconds,
        DriftThresholdMilliseconds = DriftThresholdMilliseconds
    };

    public static MonitorSettings LoadServiceTiming(string path) =>
        (Load(path) ?? throw new InvalidDataException("Service settings are missing. Save settings in GPS Control or reinstall the service.")).ServiceTiming;

    public void SaveServiceTiming(string path)
    {
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            throw new DirectoryNotFoundException("The service settings folder is missing. Reinstall the service.");
        ServiceTiming.Save(path);
    }

    public static MonitorSettings? Load(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 16384)
                throw new InvalidDataException("The settings file is too large.");

            var settings = JsonSerializer.Deserialize<MonitorSettings>(stream);
            if (settings is not { IsValid: true })
                throw new InvalidDataException("The settings are invalid or use an unsupported version.");

            return settings;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public void Save(string path)
    {
        if (!IsValid)
            throw new InvalidDataException("Choose a valid COM port and baud rate.");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string pendingPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(pendingPath, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, this, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(pendingPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(pendingPath))
                File.Delete(pendingPath);
        }
    }
}
