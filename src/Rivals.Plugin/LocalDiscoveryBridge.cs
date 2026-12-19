using System.Buffers.Binary;
using System.IO.Pipes;
using Rivals.Rules;

namespace Rivals.Plugin;

// Only the reserved processes on this Windows account get the temporary relay code.
internal sealed class LocalDiscoveryBridge : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource<ulong> peer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<InternetLobbyCode> invite = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public LocalDiscoveryBridge(Guid reservation, bool host, ulong local, TimeSpan timeout)
    {
        stop.CancelAfter(timeout);
        var name = "Rivals-local-" + reservation.ToString("N");
        Completed = host ? Host(name, stop.Token) : Join(name, local, stop.Token);
    }

    public Task<ulong> Peer => peer.Task;
    public Task<InternetLobbyCode> Completed { get; }
    public void Publish(InternetLobbyCode code) => invite.TrySetResult(code);

    private async Task<InternetLobbyCode> Host(string name, CancellationToken token)
    {
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var interrupt = token.Register(() => { invite.TrySetCanceled(); pipe.Dispose(); });
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        var identity = new byte[8];
        await ReadExactly(pipe, identity, token).ConfigureAwait(false);
        peer.TrySetResult(BinaryPrimitives.ReadUInt64LittleEndian(identity));
        var code = await invite.Task.ConfigureAwait(false);
        var packet = new byte[24];
        BinaryPrimitives.WriteUInt64LittleEndian(packet, code.Host);
        code.Secret.TryWriteBytes(packet.AsSpan(8));
        await pipe.WriteAsync(packet, 0, packet.Length, token).ConfigureAwait(false);
        return code;
    }

    private static async Task<InternetLobbyCode> Join(string name, ulong local, CancellationToken token)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var interrupt = token.Register(pipe.Dispose);
        await pipe.ConnectAsync(token).ConfigureAwait(false);
        var identity = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(identity, local);
        await pipe.WriteAsync(identity, 0, identity.Length, token).ConfigureAwait(false);
        var packet = new byte[24];
        await ReadExactly(pipe, packet, token).ConfigureAwait(false);
        return new InternetLobbyCode(BinaryPrimitives.ReadUInt64LittleEndian(packet), new Guid(packet.AsSpan(8)));
    }

    private static async Task ReadExactly(Stream stream, byte[] bytes, CancellationToken token)
    {
        var offset = 0;
        while (offset < bytes.Length)
        {
            var count = await stream.ReadAsync(bytes, offset, bytes.Length - offset, token).ConfigureAwait(false);
            if (count == 0)
                throw new EndOfStreamException();
            offset += count;
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
        _ = Completed.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
