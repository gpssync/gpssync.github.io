using System.Text.Json;

namespace GPSControl;

internal static class ClockCorrectionAudit
{
    private const int MaximumLogBytes = 256 * 1024;

    public static void Append(string directory, string receiverPort, ClockWriteResult result)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "clock-corrections.log");
        if (File.Exists(path) && new FileInfo(path).Length >= MaximumLogBytes)
            File.Move(path, path + ".previous", overwrite: true);

        var entry = new
        {
            Utc = result.SystemUtcAfter,
            Receiver = receiverPort,
            result.SystemUtcBefore,
            result.RequestedUtc,
            OffsetMilliseconds = result.Offset?.TotalMilliseconds,
            Outcome = result.Outcome.ToString(),
            result.NativeError
        };
        File.AppendAllText(path, JsonSerializer.Serialize(entry) + Environment.NewLine);
    }
}
