using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace GPSControl;

internal sealed record ReceiverStatusFrame(long PublishedAt, string Status, GpsTime? Time, string TimeStatus,
    GpsFix? Fix, SatellitesInView? GpView, SatellitesInView? GnView,
    string SynchronizationStatus = "Waiting for GPS synchronization", MonitorSettings? AppliedSettings = null);

internal static class GpsServiceStatus
{
    public const string PipeName = "GPSControl.2.0.ReceiverStatus";
    private const int MaximumFrameBytes = 16 * 1024;
    // Windows' pipe-open path also requests read attributes, even for an input-only client.
    private const PipeAccessRights ClientAccess = PipeAccessRights.Read | PipeAccessRights.Synchronize;
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(2);
    private static readonly SecurityIdentifier ServiceAccount = new(GpsWindowsService.AccountSid);

    public static NamedPipeServerStream OpenServer(SecurityIdentifier subscriber, string pipeName = PipeName)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetOwner(identity.User!);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(subscriber, ClientAccess, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            ClientAccess, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, MaximumFrameBytes, security);
    }

    public static async Task PublishAsync(NamedPipeServerStream server, Func<ReceiverSnapshot> snapshot,
        CancellationToken stopping)
    {
        using (server)
        {
            try
            {
                while (!stopping.IsCancellationRequested)
                {
                    await server.WaitForConnectionAsync(stopping);
                    using var exchange = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                    exchange.CancelAfter(ExchangeTimeout);
                    try
                    {
                        ReceiverSnapshot current = snapshot();
                        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new ReceiverStatusFrame(Stopwatch.GetTimestamp(),
                            current.Status, current.Time, current.TimeStatus, current.Fix, current.GpView, current.GnView, current.SynchronizationStatus,
                            current.Request.Settings));
                        if (payload.Length > MaximumFrameBytes)
                            throw new InvalidDataException("The receiver status is too large.");

                        byte[] length = new byte[sizeof(int)];
                        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
                        await server.WriteAsync(length, exchange.Token);
                        await server.WriteAsync(payload, exchange.Token);

                        // Give the subscriber time to consume the frame before disconnect drops unread bytes.
                        // A slow client retries, and it never needs write access to the privileged pipe.
                        await Task.Delay(250, exchange.Token);
                    }
                    catch (Exception error) when (error is IOException or OperationCanceledException)
                    {
                        Debug.WriteLine(error.Message);
                    }
                    finally
                    {
                        server.Disconnect();
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        }
    }

    public static async Task<ReceiverStatusFrame?> ReadAsync(CancellationToken stopping, string pipeName = PipeName,
        SecurityIdentifier? expectedPublisher = null)
    {
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        exchange.CancelAfter(ExchangeTimeout);
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, ClientAccess, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification, HandleInheritability.None);
            await client.ConnectAsync(exchange.Token);
            if (!Equals(client.GetAccessControl().GetOwner(typeof(SecurityIdentifier)), expectedPublisher ?? ServiceAccount))
                return null;

            byte[] length = new byte[sizeof(int)];
            await client.ReadExactlyAsync(length, exchange.Token);
            int bytes = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (bytes is <= 0 or > MaximumFrameBytes)
                return null;

            byte[] payload = new byte[bytes];
            await client.ReadExactlyAsync(payload, exchange.Token);
            ReceiverStatusFrame? frame = JsonSerializer.Deserialize<ReceiverStatusFrame>(payload);
            long now = Stopwatch.GetTimestamp();
            return frame is not null && frame.PublishedAt <= now &&
                Stopwatch.GetElapsedTime(frame.PublishedAt, now) <= ExchangeTimeout ? frame : null;
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine(error.Message);
            return null;
        }
    }
}
