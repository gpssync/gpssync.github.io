using System.Diagnostics;
using System.Globalization;

namespace GPSControl;

internal sealed record GpsTime(DateTimeOffset Utc, long ReceivedAt, bool CorrectionTrusted = true)
{
    public DateTimeOffset EstimateAt(long timestamp) => Utc + Stopwatch.GetElapsedTime(ReceivedAt, timestamp);
}

internal sealed record GpsFix(int Quality, int? SatellitesInUse,
    decimal? Latitude, decimal? Longitude, decimal? AltitudeMetres, long ReceivedAt);
internal sealed record SatellitesInView(int Count, long ReceivedAt);

internal sealed class NmeaMonitor
{
    public const int MaximumLineLength = 128;
    public static readonly TimeSpan TimeFreshness = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan TelemetryFreshness = TimeSpan.FromSeconds(10);
    private static readonly CultureInfo ProtocolCulture = CultureInfo.InvariantCulture;
    private readonly char[] _line = new char[MaximumLineLength];
    private int _length;
    private DateTimeOffset? _lastRmcUtc;

    public GpsTime? Time { get; private set; }
    public GpsFix? Fix { get; private set; }
    public SatellitesInView? GpView { get; private set; }
    public SatellitesInView? GnView { get; private set; }
    public string TimeStatus { get; private set; } = "Waiting for valid RMC";
    internal event Action<GpsTime?>? RmcObserved;

    public bool ReceiveByte(byte value, long timestamp)
    {
        if (value == '$')
        {
            RejectPartialRmc();
            _length = 1;
            _line[0] = '$';
            return false;
        }

        if (_length == 0)
            return false;

        if (value == '\n')
        {
            int length = _length;
            _length = 0;
            if (_line[length - 1] == '\r')
                length--;
            return ReceiveSentence(_line.AsSpan(0, length), timestamp);
        }

        if (_length == _line.Length || (value != '\r' && value is < 32 or > 126) ||
            _line[_length - 1] == '\r')
        {
            RejectPartialRmc();
            _length = 0;
            return false;
        }

        _line[_length++] = (char)value;
        return false;
    }

    private bool ReceiveSentence(ReadOnlySpan<char> sentence, long timestamp)
    {
        bool isRmc = HasRmcHeader(sentence);
        int checksumStart = sentence.IndexOf('*');
        if (checksumStart < 6 || checksumStart != sentence.Length - 3 ||
            !byte.TryParse(sentence[(checksumStart + 1)..], NumberStyles.AllowHexSpecifier,
                ProtocolCulture, out byte checksum))
        {
            if (isRmc)
                RmcObserved?.Invoke(null);
            return false;
        }

        byte actual = 0;
        foreach (char value in sentence[1..checksumStart])
            actual ^= (byte)value;
        if (actual != checksum)
        {
            if (isRmc)
                RmcObserved?.Invoke(null);
            return false;
        }

        string[] fields = sentence[1..checksumStart].ToString().Split(',');
        switch (fields[0])
        {
            case "GPRMC":
            case "GNRMC":
                bool accepted = ReceiveRmc(fields, timestamp);
                RmcObserved?.Invoke(accepted ? Time : null);
                return accepted;
            case "GPGGA":
            case "GNGGA":
                ReceiveGga(fields, timestamp);
                break;
            case "GPGSV":
            case "GNGSV":
                if (fields.Length >= 4 && Number(fields[1], 1, 99, out int messages) &&
                    Number(fields[2], 1, messages, out _) && Number(fields[3], 0, 999, out int inView))
                {
                    if (fields[0] == "GPGSV")
                        GpView = new(inView, timestamp);
                    else
                        GnView = new(inView, timestamp);
                }
                break;
        }
        return false;
    }

    private static bool HasRmcHeader(ReadOnlySpan<char> sentence) =>
        sentence.StartsWith("$GPRMC,", StringComparison.Ordinal) ||
        sentence.StartsWith("$GNRMC,", StringComparison.Ordinal);

    private void RejectPartialRmc()
    {
        if (RmcObserved is not null && HasRmcHeader(_line.AsSpan(0, _length)))
            RmcObserved.Invoke(null);
    }

    private bool ReceiveRmc(string[] fields, long timestamp)
    {
        if (fields.Length < 10 || fields[2] != "A" ||
            (fields.Length > 12 && fields[12] is "N" or "V"))
        {
            Time = null;
            TimeStatus = "RMC has no valid fix";
            return false;
        }

        if (!TryUtc(fields[1], fields[9], out DateTimeOffset utc))
        {
            Time = null;
            TimeStatus = "RMC date or time is invalid";
            return false;
        }

        if (utc == _lastRmcUtc)
        {
            Time = null;
            TimeStatus = "RMC time is repeated";
            return false;
        }

        if (utc < _lastRmcUtc)
        {
            _lastRmcUtc = utc;
            Time = null;
            TimeStatus = "RMC time moved backward";
            return false;
        }

        _lastRmcUtc = utc;
        bool trustedMode = fields.Length <= 12 || fields[12] is "" or "A" or "D" or "P" or "R" or "F";
        bool trustedNavigation = fields.Length <= 13 || fields[13] is "" or "S";
        Time = new(utc, timestamp, trustedMode && trustedNavigation);
        TimeStatus = "Valid RMC";
        return true;
    }

    private static bool TryUtc(string time, string date, out DateTimeOffset utc)
    {
        utc = default;
        // RMC has a two-digit year. Interpret it explicitly as 2000–2099.
        if (date.Length != 6 || time.Length is < 6 or > 14 ||
            (time.Length > 6 && (time[6] != '.' || time.Length == 7)))
            return false;

        string value = date[..4] + "20" + date[4..] + time;
        string format = "ddMMyyyyHHmmss" + (time.Length > 6 ? "." + new string('f', time.Length - 7) : "");
        return DateTimeOffset.TryParseExact(value, format, ProtocolCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);
    }

    private void ReceiveGga(string[] fields, long timestamp)
    {
        if (fields.Length < 11 || !Number(fields[6], 0, 99, out int quality))
            return;

        int? satellites = Number(fields[7], 0, 99, out int used) ? used : null;
        decimal? latitude = null, longitude = null, altitude = null;
        if (quality is >= 1 and <= 8)
        {
            latitude = Coordinate(fields[2], fields[3], 2, 90, "N", "S");
            longitude = Coordinate(fields[4], fields[5], 3, 180, "E", "W");
            if (latitude is null || longitude is null)
                latitude = longitude = null;
            if (fields[10] == "M" && decimal.TryParse(fields[9],
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, ProtocolCulture, out decimal metres))
                altitude = metres;
        }
        Fix = new(quality, satellites, latitude, longitude, altitude, timestamp);
    }

    private static decimal? Coordinate(string value, string hemisphere, int degreeDigits,
        int maximumDegrees, string positive, string negative)
    {
        if ((hemisphere != positive && hemisphere != negative) || value.Length < degreeDigits + 2 ||
            !char.IsAsciiDigit(value[degreeDigits]) || !char.IsAsciiDigit(value[degreeDigits + 1]) ||
            (value.Length > degreeDigits + 2 && value[degreeDigits + 2] != '.') ||
            !Number(value[..degreeDigits], 0, maximumDegrees, out int degrees) ||
            !decimal.TryParse(value.AsSpan(degreeDigits), NumberStyles.AllowDecimalPoint, ProtocolCulture,
                out decimal minutes) || minutes >= 60 || (degrees == maximumDegrees && minutes != 0))
            return null;

        decimal coordinate = degrees + minutes / 60;
        return hemisphere == negative ? -coordinate : coordinate;
    }

    private static bool Number(string value, int min, int max, out int number) =>
        int.TryParse(value, NumberStyles.None, ProtocolCulture, out number) && number >= min && number <= max;
}
