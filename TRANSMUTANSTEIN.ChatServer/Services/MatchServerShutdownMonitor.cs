namespace TRANSMUTANSTEIN.ChatServer.Services;

/// <summary>
///     Subscribes to <see cref="DistributedCacheExtensions.MatchServerShutdownChannel"/> on the distributed cache and releases the match which a match server was given but has not announced whenever the master server publishes the match server's shutdown.
///     A match server requests its shutdown from the master server alone, and the chat server cannot tell the end of its connection from that of a connection which is about to be replaced.
/// </summary>
public class MatchServerShutdownMonitor(IConnectionMultiplexer distributedCacheProvider, IDatabase distributedCacheStore, ILogger<MatchServerShutdownMonitor> logger) : IHostedService
{
    private ChannelMessageQueue? ShutdownQueue { get; set; }

    private static readonly RedisChannel MatchServerShutdownChannel = RedisChannel.Literal(DistributedCacheExtensions.MatchServerShutdownChannel);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ISubscriber subscriber = distributedCacheProvider.GetSubscriber();

        ShutdownQueue = await subscriber.SubscribeAsync(MatchServerShutdownChannel);

        ShutdownQueue.OnMessage(HandleMatchServerShutdown);

        logger.LogInformation(@"Subscribed To Match Server Shutdown Event Channel ""{Channel}""", DistributedCacheExtensions.MatchServerShutdownChannel);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (ShutdownQueue is null)
            return;

        await ShutdownQueue.UnsubscribeAsync();

        logger.LogInformation(@"Unsubscribed From Match Server Shutdown Event Channel ""{Channel}""", DistributedCacheExtensions.MatchServerShutdownChannel);
    }

    private async Task HandleMatchServerShutdown(ChannelMessage channelMessage)
    {
        logger.LogDebug(@"Match Server ID ""{MatchServerID}"" Has Shut Down", channelMessage.Message.ToString());

        // Every Failure Is Caught Here, Because The Subscription Discards A Handler's Exception Without Logging It
        try
        {
            await MatchmakingService.ReleaseMatchesOfEndedMatchServers(distributedCacheStore);
        }

        catch (Exception exception)
        {
            logger.LogError(exception, @"Failed To Handle The Shutdown Of Match Server ID ""{MatchServerID}""", channelMessage.Message.ToString());
        }
    }
}
