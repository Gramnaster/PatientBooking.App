using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using StackExchange.Redis;

namespace PatientBooking.Api.Realtime;

// Carries revokes, board invalidations, and events between instances. Local delivery never depends on it,
// which is why SignalR's Redis backplane is not used: it closes new connections while Redis is down.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by dependency injection.")]
internal sealed class ValkeyRealtimeBackplaneChannel(
    IConfiguration configuration,
    UserConnectionRegistry registry,
    ClinicBoardInvalidationBus bus,
    RealtimeDispatchQueue queue,
    ILogger<ValkeyRealtimeBackplaneChannel> logger
) : BackgroundService
{
    private const string DispatchChannel = "PatientBooking.SignalR.Dispatch";
    private const string RevokeUserChannel = "PatientBooking.SignalR.RevokeUser";
    private const string BoardDirtyChannel = "PatientBooking.SignalR.BoardDirty";
    private const int TimeoutMilliseconds = 500;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private ConnectionMultiplexer? _connection;

    public void PublishDispatch(RealtimeDispatchItem item) =>
        Publish(DispatchChannel, new BackplaneMessage(_instanceId, Item: item));

    public void PublishRevokeUser(string userId) =>
        Publish(RevokeUserChannel, new BackplaneMessage(_instanceId, UserId: userId));

    public void PublishBoardDirty(int clinicId, DateOnly date) =>
        Publish(BoardDirtyChannel, new BackplaneMessage(_instanceId, ClinicId: clinicId, Date: date));

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (Interlocked.Exchange(ref _connection, value: null) is { } connection)
        {
            await connection.DisposeAsync();
        }
    }

    public override void Dispose()
    {
        if (_connection is not null)
        {
            _connection.Dispose();
            _connection = null;
        }

        base.Dispose();
    }

    [SuppressMessage("Design", "CA1031", Justification = "An unreachable Valkey must never stop the host.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration.GetConnectionString("cache");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _connection ??= await ConnectionMultiplexer.ConnectAsync(CreateOptions(connectionString));
                await SubscribeAsync(_connection.GetSubscriber());
                logger.LogBackplaneSubscribed();
                return;
            }
            catch (Exception exception)
            {
                logger.LogBackplaneUnavailable(exception);
            }

            await Task.Delay(RetryDelay, stoppingToken);
        }
    }

    private static ConfigurationOptions CreateOptions(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = TimeoutMilliseconds;
        options.SyncTimeout = TimeoutMilliseconds;
        options.AsyncTimeout = TimeoutMilliseconds;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        return options;
    }

    // All three or none: a partial subscription is removed so the retry cannot register a handler twice.
    private async Task SubscribeAsync(ISubscriber subscriber)
    {
        try
        {
            await subscriber.SubscribeAsync(RedisChannel.Literal(DispatchChannel), OnDispatch);
            await subscriber.SubscribeAsync(RedisChannel.Literal(RevokeUserChannel), OnRevokeUser);
            await subscriber.SubscribeAsync(RedisChannel.Literal(BoardDirtyChannel), OnBoardDirty);
        }
        catch
        {
            await subscriber.UnsubscribeAllAsync(CommandFlags.FireAndForget);
            throw;
        }
    }

    private void OnDispatch(RedisChannel channel, RedisValue value)
    {
        if (Read(channel, value) is not { Item: { } item })
        {
            return;
        }

        queue.Enqueue(item with { IsRemote = true });
    }

    private void OnRevokeUser(RedisChannel channel, RedisValue value)
    {
        if (Read(channel, value) is { UserId: { Length: > 0 } userId })
        {
            registry.AbortUser(userId);
        }
    }

    private void OnBoardDirty(RedisChannel channel, RedisValue value)
    {
        if (Read(channel, value) is { ClinicId: { } clinicId, Date: { } date })
        {
            bus.Signal(clinicId, date);
        }
    }

    // Null for this instance's own messages, which were already handled locally, and for unreadable ones.
    private BackplaneMessage? Read(RedisChannel channel, RedisValue value)
    {
        try
        {
            var message = JsonSerializer.Deserialize(value.ToString(), BackplaneJsonContext.Default.BackplaneMessage);
            return string.Equals(message?.Origin, _instanceId, StringComparison.Ordinal) ? null : message;
        }
        catch (JsonException)
        {
            logger.LogBackplaneMessageIgnored(channel.ToString());
            return null;
        }
    }

    // Fire-and-forget on the caller's thread: a write request never waits for Valkey.
    [SuppressMessage("Design", "CA1031", Justification = "A lost publish must not fail a committed write.")]
    private void Publish(string channel, BackplaneMessage message)
    {
        if (_connection is not { } connection)
        {
            return;
        }

        try
        {
            connection.GetSubscriber().Publish(
                RedisChannel.Literal(channel),
                JsonSerializer.Serialize(message, BackplaneJsonContext.Default.BackplaneMessage),
                CommandFlags.FireAndForget
            );
        }
        catch (Exception exception)
        {
            logger.LogBackplanePublishFailed(exception, channel);
        }
    }
}
