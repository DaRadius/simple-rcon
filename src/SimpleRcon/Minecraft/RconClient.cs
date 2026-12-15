using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace SimpleRcon.Minecraft;

/// <summary>
/// One RCON connection. Commands are sent one at a time, and the connection is kept open between
/// them, because the server writes a log line for every new connection.
/// Packet: int32 length, int32 id, int32 type, UTF-8 body, two zero bytes.
/// </summary>
public sealed partial class RconClient : IAsyncDisposable
{
    const int TypeLogin = 3, TypeCommand = 2, TypeEnd = 200;

    // The server reads each packet into a 1460 byte buffer, so anything longer is cut off.
    const int MaxCommandBytes = 1446;

    // Replies over 4096 characters are split over several packets.
    const int SplitThreshold = 4000;

    readonly SemaphoreSlim _gate = new(1, 1);
    TcpClient? _tcp;
    int _nextId = 1;

    public bool Connected => _tcp is { Connected: true };

    public async Task ConnectAsync(string host, int port, string password, TimeSpan timeout, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Close();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var tcp = new TcpClient { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(host, port, cts.Token);
                var stream = tcp.GetStream();
                var id = NextId();
                await WriteAsync(stream, id, TypeLogin, password, cts.Token);
                var reply = await ReadAsync(stream, cts.Token);
                // Some servers send an empty packet before the login reply.
                if (reply.Type == 0 && reply.Id == id) reply = await ReadAsync(stream, cts.Token);
                if (reply.Id == -1) throw new UserError("The server refused the RCON password in server.properties. Restart the server if the password was changed while it was running.");
                if (reply.Id != id) throw new IOException("Unexpected reply to the RCON login.");
                _tcp = tcp;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                tcp.Dispose();
                throw new TimeoutException($"RCON port {port} did not answer.");
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<string> SendAsync(string command, TimeSpan timeout, CancellationToken ct = default)
    {
        if (Encoding.UTF8.GetByteCount(command) > MaxCommandBytes)
            throw new UserError($"That command is too long for RCON (the limit is {MaxCommandBytes} bytes).");

        await _gate.WaitAsync(ct);
        try
        {
            if (_tcp is null) throw new IOException("RCON is not connected.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                var stream = _tcp.GetStream();
                var id = NextId();
                await WriteAsync(stream, id, TypeCommand, command, cts.Token);

                Packet packet;
                do packet = await ReadAsync(stream, cts.Token); while (packet.Id != id);
                if (Encoding.UTF8.GetByteCount(packet.Body) < SplitThreshold) return StripFormatting(packet.Body);

                // Long reply: ask for something harmless and read until its answer arrives. It is sent
                // only now because the server drops the connection when two packets arrive together.
                var text = new StringBuilder(packet.Body);
                var end = NextId();
                await WriteAsync(stream, end, TypeEnd, "", cts.Token);
                while ((packet = await ReadAsync(stream, cts.Token)).Id != end)
                    if (packet.Id == id) text.Append(packet.Body);
                return StripFormatting(text.ToString());
            }
            catch (Exception e)
            {
                // After a failure the stream may be part way through a packet, so start again.
                Close();
                if (e is OperationCanceledException && !ct.IsCancellationRequested)
                    throw new TimeoutException("The server did not answer the command in time.");
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task DisconnectAsync()
    {
        await _gate.WaitAsync();
        try { Close(); }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();

    void Close()
    {
        _tcp?.Dispose();
        _tcp = null;
    }

    int NextId() => _nextId = _nextId >= int.MaxValue - 1 ? 1 : _nextId + 1;

    readonly record struct Packet(int Id, int Type, string Body);

    static async Task WriteAsync(NetworkStream stream, int id, int type, string body, CancellationToken ct)
    {
        var length = Encoding.UTF8.GetByteCount(body);
        var buffer = new byte[14 + length];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, 10 + length);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4), id);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(8), type);
        Encoding.UTF8.GetBytes(body, buffer.AsSpan(12));
        await stream.WriteAsync(buffer, ct);
    }

    static async Task<Packet> ReadAsync(NetworkStream stream, CancellationToken ct)
    {
        var head = new byte[4];
        await stream.ReadExactlyAsync(head, ct);
        var length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length is < 10 or > 4 * 1024 * 1024) throw new IOException($"Malformed RCON packet (length {length}).");
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, ct);
        return new(
            BinaryPrimitives.ReadInt32LittleEndian(data),
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)),
            Encoding.UTF8.GetString(data, 8, length - 10));
    }

    [GeneratedRegex("§.")]
    private static partial Regex Formatting();

    public static string StripFormatting(string text) => Formatting().Replace(text, "");
}
