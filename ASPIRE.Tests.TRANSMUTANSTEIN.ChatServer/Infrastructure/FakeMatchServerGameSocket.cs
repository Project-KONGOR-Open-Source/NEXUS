namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Infrastructure;

/// <summary>
///     Stands in for the game socket of a match server, answering reconnect queries the way a watermarking match server does.
///     It reads the query from the copy that follows the watermark area, and answers in the watermarked layout.
/// </summary>
internal sealed class FakeMatchServerGameSocket : IAsyncDisposable
{
    private const int QueryOffset = 40;

    private readonly UdpClient Socket;
    private readonly CancellationTokenSource Cancellation = new ();
    private readonly Task Listener;

    private FakeMatchServerGameSocket(uint slotTimeRemaining, bool slotConnected)
    {
        SlotTimeRemaining = slotTimeRemaining;
        SlotConnected = slotConnected;
        Socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        Port = ((IPEndPoint) Socket.Client.LocalEndPoint!).Port;
        Listener = Listen();
    }

    public int Port { get; }

    public uint SlotTimeRemaining { get; set; }

    /// <summary>
    ///     Whether the slot still has a connection, as it has while the slot account plays on from another machine, and for which the match server gives a time as ordinary as that of a slot without one.
    /// </summary>
    public bool SlotConnected { get; set; }

    public bool Answers { get; set; } = true;

    public int IgnoredRequestsRemaining { get; set; }

    public ConcurrentQueue<(int MatchID, int AccountID)> Requests { get; } = new ();

    public static FakeMatchServerGameSocket Start(uint slotTimeRemaining, bool slotConnected = false) => new (slotTimeRemaining, slotConnected);

    private async Task Listen()
    {
        try
        {
            while (Cancellation.IsCancellationRequested is false)
            {
                UdpReceiveResult received = await Socket.ReceiveAsync(Cancellation.Token);
                byte[] request = received.Buffer;

                if (request.Length < QueryOffset + 12)
                    continue;

                int matchID = BitConverter.ToInt32(request, QueryOffset + 4);
                int accountID = BitConverter.ToInt32(request, QueryOffset + 8);

                Requests.Enqueue((matchID, accountID));

                if (Answers is false)
                    continue;

                if (IgnoredRequestsRemaining > 0)
                {
                    IgnoredRequestsRemaining--;

                    continue;
                }

                byte[] response = new byte[49];
                response[43] = 0x6F;
                BitConverter.TryWriteBytes(response.AsSpan(44), SlotTimeRemaining);
                response[48] = SlotConnected ? (byte) 1 : (byte) 0;

                await Socket.SendAsync(response, received.RemoteEndPoint, Cancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Cancellation.CancelAsync();
        Socket.Dispose();

        await Listener;

        Cancellation.Dispose();
    }
}
