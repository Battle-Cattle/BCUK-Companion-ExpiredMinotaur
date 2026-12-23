using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BCUKCompanion.ExpiredMinotaur.Wiz;

namespace BCUKCompanion.ExpiredMinotaur.Tests.Wiz;

/// <summary>
/// A WiZ device on a loopback UDP port: answers each request with whatever <see cref="Reply"/>
/// returns (null drops it), recording every request it gets.
/// </summary>
internal sealed class FakeWizDevice : IDisposable
{
    private const string DrainMarker = "drain";

    private readonly UdpClient socket;
    private TaskCompletionSource drained = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;

    public FakeWizDevice(Func<string, int, string?> reply, IPAddress? address = null, int port = 0)
    {
        socket = new UdpClient(new IPEndPoint(address ?? IPAddress.Loopback, port));
        Reply = reply;
        loop = Task.Run(ListenAsync);
    }

    /// <summary>Picks the reply to a request, given its text and its 1-based number.</summary>
    public Func<string, int, string?> Reply { get; set; }

    /// <summary>Runs after each reply, with the sender's endpoint, so a test can send extra datagrams.</summary>
    public Action<IPEndPoint>? AfterReply { get; set; }

    public ConcurrentQueue<string> Requests { get; } = new();

    public int Port => (socket.Client.LocalEndPoint as IPEndPoint ?? throw new InvalidOperationException("The socket isn't bound.")).Port;

    public string IpAddress => (socket.Client.LocalEndPoint as IPEndPoint ?? throw new InvalidOperationException("The socket isn't bound.")).Address.ToString();

    public WizClient CreateClient(TimeProvider? effectClock = null) =>
        new(Port, IPAddress.Loopback) { EffectClock = effectClock ?? TimeProvider.System };

    public void Send(string text, IPEndPoint to) => socket.Send(Encoding.UTF8.GetBytes(text), to);

    /// <summary>
    /// Completes once everything sent to the device before this call is in <see cref="Requests"/>.
    /// Loopback datagrams queue in the order they're sent, so a marker sent now is read after them.
    /// </summary>
    public async Task DrainAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        drained = done;
        using var sender = new UdpClient();
        var bytes = Encoding.UTF8.GetBytes(DrainMarker);
        sender.Send(bytes, new IPEndPoint(IPAddress.Parse(IpAddress), Port));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private async Task ListenAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await socket.ReceiveAsync(stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            var request = Encoding.UTF8.GetString(received.Buffer);
            if (request == DrainMarker)
            {
                drained.TrySetResult();
                continue;
            }

            Requests.Enqueue(request);
            var reply = Reply(request, Requests.Count);
            if (reply is not null)
            {
                Send(reply, received.RemoteEndPoint);
            }

            AfterReply?.Invoke(received.RemoteEndPoint);
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        socket.Dispose();
        loop.Wait(TimeSpan.FromSeconds(5));
    }
}
