using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// The fleet's connection layer: the connect queue every account passes, a
/// bounded and cancellable connect, shared route resolution, and the package
/// inflation every received frame goes through.
/// </summary>
public class ConnectionStabilityTests
{
    private const string FleetRouteHost = "fleet-route.invalid";

    private static readonly Type AccountType =
        typeof(BackendService).GetNestedType("Account", BindingFlags.NonPublic)!;

    private static object NewAccount(string id, Action<string, JsonObject?>? onEvent = null)
    {
        Action<string, string?, JsonObject?> emit = (kind, _, data) => onEvent?.Invoke(kind, data);
        var ctor = AccountType.GetConstructors()
            .Single(c => c.GetParameters().Length == 3);
        return ctor.Invoke([id, emit, null]);
    }

    private static object? GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(target);

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(target, value);

    private static object? Invoke(object target, string name, params object?[] args)
    {
        var method = target.GetType()
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Single(m => m.Name == name && !m.IsGenericMethod && m.GetParameters().Length == args.Length);
        try
        {
            return method.Invoke(target, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }

    private static void Shutdown(object account)
    {
        try
        {
            Invoke(account, "Shutdown");
        }
        catch (Exception)
        {
            // Best-effort thread cleanup between tests.
        }
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
                return true;
            Thread.Sleep(10);
        }

        return condition();
    }

    private sealed class EnvironmentVariable : IDisposable
    {
        private readonly string _name;
        private readonly string? _before;

        public EnvironmentVariable(string name, string value)
        {
            _name = name;
            _before = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _before);
    }

    /// <summary>A resolver that answers the fleet test host with one address and declines every other.</summary>
    private static Func<string, List<(string Ip, string Source)>?> AnswerOnly(string ip) =>
        host => host == FleetRouteHost
            ? new List<(string Ip, string Source)> { (ip, "test") }
            : null;

    // ---- Auto Connect retry pacing -----------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(12)]
    public void JitteredAutoConnectRetryDelay_StaysBetweenHalfAndTheFullBackoff(int failures)
    {
        var backoff = BackendService.AutoConnectRetryDelay(failures, loginRejected: false);
        var shortest = BackendService.JitteredAutoConnectRetryDelay(failures, false, () => 0.0);
        var longest = BackendService.JitteredAutoConnectRetryDelay(failures, false, () => 1.0);
        Assert.Equal(backoff / 2, shortest);
        Assert.Equal(backoff, longest);

        // Every draw stays inside the window: an account never waits less
        // than half the backoff, nor more than the whole of it.
        for (var sample = 0; sample < 200; sample++)
        {
            var delay = BackendService.JitteredAutoConnectRetryDelay(failures, false);
            Assert.InRange(delay, shortest, longest);
        }
    }

    [Fact]
    public void JitteredAutoConnectRetryDelay_RejectedLoginAlsoSpreadsOut()
    {
        var backoff = BackendService.AutoConnectRetryDelay(1, loginRejected: true);
        Assert.Equal(TimeSpan.FromMinutes(5), backoff);
        Assert.Equal(TimeSpan.FromMinutes(2.5),
            BackendService.JitteredAutoConnectRetryDelay(1, true, () => 0.0));
        Assert.Equal(backoff, BackendService.JitteredAutoConnectRetryDelay(1, true, () => 1.0));
    }

    // ---- the fleet's connect queue -----------------------------------------

    [Fact]
    public void ConnectConcurrency_DefaultsToFiveAndClampsTheOverride()
    {
        var before = Environment.GetEnvironmentVariable("DLS_CONNECT_CONCURRENCY");
        try
        {
            Environment.SetEnvironmentVariable("DLS_CONNECT_CONCURRENCY", null);
            Assert.Equal(5, BackendService.ConnectConcurrency);
            Assert.Equal(5, ConnectPacing.Concurrency);

            Environment.SetEnvironmentVariable("DLS_CONNECT_CONCURRENCY", "0");
            Assert.Equal(1, BackendService.ConnectConcurrency);

            Environment.SetEnvironmentVariable("DLS_CONNECT_CONCURRENCY", "999");
            Assert.Equal(32, BackendService.ConnectConcurrency);

            Environment.SetEnvironmentVariable("DLS_CONNECT_CONCURRENCY", "9");
            Assert.Equal(9, ConnectPacing.Concurrency);

            Environment.SetEnvironmentVariable("DLS_CONNECT_CONCURRENCY", "not-a-number");
            Assert.Equal(5, BackendService.ConnectConcurrency);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DLS_CONNECT_CONCURRENCY", before);
        }
    }

    [Fact]
    public async Task ConnectPacing_RunsAtMostConcurrencyConnectsAndStartsEveryOne()
    {
        using var concurrency = new EnvironmentVariable("DLS_CONNECT_CONCURRENCY", "3");
        var inFlight = 0;
        var peak = 0;
        var started = new List<int>();
        var items = Enumerable.Range(1, 12).ToArray();

        await ConnectPacing.RunAsync(items, async item =>
        {
            var current = Interlocked.Increment(ref inFlight);
            int observedPeak;
            do
            {
                observedPeak = Volatile.Read(ref peak);
            } while (current > observedPeak &&
                     Interlocked.CompareExchange(ref peak, current, observedPeak) != observedPeak);
            lock (started)
                started.Add(item);
            await Task.Delay(20);
            Interlocked.Decrement(ref inFlight);
        }, nextStagger: () => TimeSpan.Zero);

        Assert.Equal(3, peak);
        Assert.Equal(items, started);
        Assert.Equal(0, inFlight);
    }

    [Fact]
    public async Task ConnectPacing_StopsLaunchingOnceCancelledButWaitsForTheOnesInFlight()
    {
        using var concurrency = new EnvironmentVariable("DLS_CONNECT_CONCURRENCY", "2");
        var started = 0;
        var finished = 0;

        await ConnectPacing.RunAsync(Enumerable.Range(1, 10).ToArray(), async _ =>
        {
            Interlocked.Increment(ref started);
            await Task.Delay(30);
            Interlocked.Increment(ref finished);
        }, cancelled: () => Volatile.Read(ref started) >= 2, nextStagger: () => TimeSpan.Zero);

        Assert.Equal(2, started);
        // RunAsync returned only once the connects it had started were done.
        Assert.Equal(2, finished);
    }

    [Fact]
    public void ConnectPacing_StaggerStaysInsideItsWindow()
    {
        for (var sample = 0; sample < 200; sample++)
        {
            Assert.InRange(ConnectPacing.NextStagger(),
                TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(1500));
        }
    }

    [Fact]
    public async Task WaitForConnectSlot_QueuesAndIsCancelledByADisconnect()
    {
        using var concurrency = new EnvironmentVariable("DLS_CONNECT_CONCURRENCY", "1");
        var account = NewAccount("connect-queue-test-account.json");
        try
        {
            var gate = (SemaphoreSlim)GetField(account, "_connectGate")!;
            Assert.True((bool)Invoke(account, "WaitForConnectSlot", (Func<bool>)(() => false))!);
            Assert.Equal(0, gate.CurrentCount);

            // The only slot is taken: the next connect waits in the queue...
            var superseded = 0;
            var waiting = Task.Run(() =>
                (bool)Invoke(account, "WaitForConnectSlot", (Func<bool>)(() => Volatile.Read(ref superseded) == 1))!);
            var early = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromMilliseconds(600)));
            Assert.NotSame(waiting, early);

            // ...until a disconnect supersedes it, which ends the wait.
            Volatile.Write(ref superseded, 1);
            Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(0, gate.CurrentCount); // a superseded connect never takes the slot

            gate.Release();
            Assert.True((bool)Invoke(account, "WaitForConnectSlot", (Func<bool>)(() => false))!);
        }
        finally
        {
            Shutdown(account);
        }
    }

    // ---- cancelling a connect ----------------------------------------------

    [Fact]
    public async Task CancelPendingConnect_ClosesTheClientAConnectIsUsing()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // The server holds every connection open: the client's socket must
        // be the one that ends it, not a server-side close.
        var held = new List<TcpClient>();
        var accepting = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    var accepted = await listener.AcceptTcpClientAsync();
                    lock (held)
                        held.Add(accepted);
                }
                catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
                {
                    break;
                }
            }
        });
        var account = NewAccount("cancel-connect-test-account.json");
        var client = new GameClient("127.0.0.1", port, 2.0);
        try
        {
            client.Connect();
            SetField(account, "_connecting", client);
            var generation = (int)GetField(account, "_sessionGeneration")!;

            Invoke(account, "CancelPendingConnect");

            // The session the connect belongs to is invalidated the way a disconnect does...
            Assert.NotEqual(generation, (int)GetField(account, "_sessionGeneration")!);
            // ...and its socket is closed, off the account's own thread.
            var closed = WaitUntil(() =>
            {
                try
                {
                    client.Recv(0.05);
                    return false;
                }
                catch (IOException)
                {
                    return true;
                }
            }, TimeSpan.FromSeconds(5));
            Assert.True(closed, "the socket of the cancelled connect stayed open");
        }
        finally
        {
            client.Dispose();
            listener.Stop();
            foreach (var accepted in held)
                accepted.Dispose();
            Shutdown(account);
            await accepting.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task GameClient_CloseEndsAConnectThatIsStillWaiting()
    {
        // A listener whose backlog is full never answers a new connection
        // attempt: that connect waits, which is the state Close() must end.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var parked = new List<TcpClient>();
        TcpClient? hanging = null;
        var client = new GameClient("127.0.0.1", port, 30.0);
        try
        {
            for (var attempt = 0; attempt < 64 && hanging is null; attempt++)
            {
                var probe = new TcpClient();
                var connecting = probe.ConnectAsync(IPAddress.Loopback, port);
                var done = await Task.WhenAny(connecting, Task.Delay(TimeSpan.FromMilliseconds(300)));
                if (done == connecting)
                {
                    parked.Add(probe);
                }
                else
                {
                    hanging = probe;
                }
            }

            Assert.NotNull(hanging); // the backlog is full from here on

            var pending = GetField(client, "_pendingSocket");
            Assert.Null(pending);
            var connectingClient = Task.Run(() => client.Connect());
            Assert.True(WaitUntil(() => GetField(client, "_pendingSocket") is not null, TimeSpan.FromSeconds(5)),
                "the client did not publish the socket it is waiting on");

            // The attempt has a 30 s budget: only Close() can end it this fast.
            var stopwatch = Stopwatch.StartNew();
            client.Close();
            Exception? failure = null;
            try
            {
                await connectingClient.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            // It did not quietly succeed, and it reports the close as such.
            var closed = Assert.IsType<IOException>(failure);
            Assert.Contains("closed while", closed.Message);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20),
                $"the connect waited {stopwatch.Elapsed.TotalSeconds:0.0} s instead of ending when closed");
        }
        finally
        {
            client.Dispose();
            foreach (var parkedClient in parked)
                parkedClient.Dispose();
            hanging?.Dispose();
            listener.Stop();
        }
    }

    // ---- shutdown -----------------------------------------------------------

    [Fact]
    public void Shutdown_WakesSleepingLoopsInsteadOfWaitingOutTheirSleep()
    {
        const int accountCount = 10;
        var accounts = Enumerable.Range(0, accountCount)
            .Select(index => NewAccount($"shutdown-wake-test-account-{index}.json"))
            .ToList();
        try
        {
            foreach (var account in accounts)
            {
                // Each one now has a loop that sleeps 750 ms between ticks.
                Invoke(account, "EnsureBountyWorker");
            }

            var stopwatch = Stopwatch.StartNew();
            foreach (var account in accounts)
                Invoke(account, "SignalShutdown");
            foreach (var account in accounts)
                Invoke(account, "JoinWorkers");
            stopwatch.Stop();

            foreach (var account in accounts)
            {
                var loop = (Thread)GetField(account, "_bountyWorker")!;
                Assert.False(loop.IsAlive);
            }

            // Waited out one account at a time, the sleeps added up to about
            // 500 ms per account (the join gave up before the loop woke).
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                $"shutting {accountCount} idle accounts down took {stopwatch.Elapsed.TotalSeconds:0.0} s");
        }
        finally
        {
            foreach (var account in accounts)
                Shutdown(account);
        }
    }

    // ---- route resolution ---------------------------------------------------

    [Fact]
    public async Task ResolveRoute_ConcurrentCallersShareOneResolution()
    {
        EdgeRoute.ClearRouteCache();
        var probes = 0;
        EdgeRoute.SystemResolverOverride = AnswerOnly("8.8.8.8");
        EdgeRoute.ProbeOverride = (_, _, _) =>
        {
            Interlocked.Increment(ref probes);
            return Task.Delay(150).ContinueWith(_ => (bool?)true);
        };
        try
        {
            var callers = Enumerable.Range(0, 6)
                .Select(_ => Task.Run(() => EdgeRoute.ResolveRouteAsync(FleetRouteHost, 10250)))
                .ToArray();
            var routes = await Task.WhenAll(callers);

            // One resolution, one probe, one answer for all six.
            Assert.All(routes, route => Assert.Same(routes[0], route));
            Assert.Equal(1, probes);
            Assert.Equal("8.8.8.8", routes[0].Ip);
        }
        finally
        {
            EdgeRoute.SystemResolverOverride = null;
            EdgeRoute.ProbeOverride = null;
            EdgeRoute.ClearRouteCache();
        }
    }

    [Fact]
    public async Task ResolveRoute_AFreshlyVerifiedRouteIsNotProbedAgain()
    {
        EdgeRoute.ClearRouteCache();
        var probes = 0;
        EdgeRoute.SystemResolverOverride = AnswerOnly("8.8.8.8");
        EdgeRoute.ProbeOverride = (_, _, _) =>
        {
            Interlocked.Increment(ref probes);
            return Task.FromResult<bool?>(true);
        };
        try
        {
            var first = await EdgeRoute.ResolveRouteAsync(FleetRouteHost, 10250);
            Assert.Equal(1, probes); // the resolution verified its answer

            // Inside the fresh window the cached route is used as is.
            Assert.Same(first, await EdgeRoute.ResolveRouteAsync(FleetRouteHost, 10250));
            Assert.Equal(1, probes);

            // Once the window is over it is verified again, with one probe.
            using var freshness = new EnvironmentVariable("DLS_ROUTE_FRESH_SECONDS", "0");
            Assert.Same(first, await EdgeRoute.ResolveRouteAsync(FleetRouteHost, 10250));
            Assert.Equal(2, probes);
        }
        finally
        {
            EdgeRoute.SystemResolverOverride = null;
            EdgeRoute.ProbeOverride = null;
            EdgeRoute.ClearRouteCache();
        }
    }

    [Fact]
    public async Task ResolveRoute_ARouteThatStopsAnsweringIsResolvedAgain()
    {
        EdgeRoute.ClearRouteCache();
        using var freshness = new EnvironmentVariable("DLS_ROUTE_FRESH_SECONDS", "0");
        var resolutions = 0;
        EdgeRoute.SystemResolverOverride = host =>
        {
            if (host != FleetRouteHost)
                return null;
            // The edge moved to another address after the first resolution.
            var address = Interlocked.Increment(ref resolutions) == 1 ? "8.8.8.8" : "8.8.4.4";
            return new List<(string Ip, string Source)> { (address, "test") };
        };
        var probesOfOldAddress = 0;
        EdgeRoute.ProbeOverride = (ip, _, _) => Task.FromResult<bool?>(ip == "8.8.4.4" ||
            Interlocked.Increment(ref probesOfOldAddress) == 1);
        try
        {
            var first = await EdgeRoute.ResolveRouteAsync(FleetRouteHost, 10250);
            Assert.Equal("8.8.8.8", first.Ip);

            var second = await EdgeRoute.ResolveRouteAsync(FleetRouteHost, 10250);
            Assert.Equal("8.8.4.4", second.Ip);
            Assert.Equal(2, resolutions);
        }
        finally
        {
            EdgeRoute.SystemResolverOverride = null;
            EdgeRoute.ProbeOverride = null;
            EdgeRoute.ClearRouteCache();
        }
    }

    // ---- end to end, against mock LoginServer and GameServer ---------------

    /// <summary>True when the event payload carries the boolean under that name.</summary>
    private static bool Flag(JsonObject? data, string name)
    {
        if (data is not null && data.TryGetPropertyValue(name, out var node) &&
            node is JsonValue value && value.TryGetValue<bool>(out var flag))
        {
            return flag;
        }

        return false;
    }

    private static string Describe(IEnumerable<(string Kind, JsonObject? Data)> events) =>
        string.Join(", ", events.Select(entry => entry.Kind));

    /// <summary>
    /// Points the LoginServer fallback routes at a closed local port: a mock
    /// that fails to answer must never send the test's fake login to the
    /// game's real servers.
    /// </summary>
    private sealed class OfflineLoginRoutes : IDisposable
    {
        private readonly (string Host, int Port)[] _before = EdgeRoute.LoginServers.ToArray();

        public OfflineLoginRoutes()
        {
            for (var index = 0; index < EdgeRoute.LoginServers.Length; index++)
                EdgeRoute.LoginServers[index] = ("127.0.0.1", 1);
        }

        public void Dispose()
        {
            for (var index = 0; index < EdgeRoute.LoginServers.Length; index++)
                EdgeRoute.LoginServers[index] = _before[index];
        }
    }

    /// <summary>
    /// A raw-TCP server that answers each received frame through
    /// <paramref name="answer"/> (null = nothing to say), like the game's
    /// request/reply protocol.
    /// </summary>
    private sealed class MockServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<ushort, byte[], IEnumerable<byte[]>?> _answer;

        public MockServer(Func<ushort, byte[], IEnumerable<byte[]>?> answer)
        {
            _answer = answer;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        public int Port { get; }

        /// <summary>Set once a client closed its connection to this server.</summary>
        public TaskCompletionSource<bool> ClientGone { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception exception) when (exception is SocketException or OperationCanceledException
                                                   or ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            var reader = new Protocol.FrameReader();
            var buffer = new byte[65536];
            var stream = client.GetStream();
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token);
                    if (read == 0)
                        break; // the client went away
                    foreach (var (opcode, body) in reader.Feed(buffer.AsSpan(0, read)))
                    {
                        var reply = _answer(opcode, body);
                        if (reply is null)
                            continue;
                        foreach (var frame in reply)
                            await stream.WriteAsync(frame, _stop.Token);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException
                                               or OperationCanceledException or ObjectDisposedException)
            {
            }
            finally
            {
                ClientGone.TrySetResult(true);
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }

    private static string WriteCapture(int loginPort)
    {
        var path = Path.Combine(Path.GetTempPath(), $"dls-connect-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            ls_request = new
            {
                account = 4242,
                web_session = new string('w', 40),
                udid = "connect-test-udid",
                login_server = $"127.0.0.1:{loginPort}"
            },
            device_id = "connect-test-device"
        }));
        return path;
    }

    private static BackendCommand ConnectCommand(string accountId, string capturePath, string gameServer) => new()
    {
        Action = "connect",
        Account = accountId,
        CapturePath = capturePath,
        CustomServerHost = gameServer
    };

    [Fact]
    public async Task Connect_ComesOnlineThroughTheMockServersAndFreesItsSlot()
    {
        using var concurrency = new EnvironmentVariable("DLS_CONNECT_CONCURRENCY", "1");
        using var routes = new OfflineLoginRoutes();
        const string accountId = "connect-end-to-end-test-account.json";
        using var login = new MockServer((opcode, _) => opcode != Protocol.LsLoginReq
            ? null
            : new[]
            {
                Protocol.Pack(Protocol.LsLoginReply, Protocol.Concat(
                    Protocol.FVarint(Protocol.LayoutField("MsgLS2CLLoginReply", "PlayerId", 1), 4242),
                    Protocol.FBytes(Protocol.LayoutField("MsgLS2CLLoginReply", "LoginSession", 3), "mock-game-session"),
                    Protocol.FVarint(Protocol.LayoutField("MsgLS2CLLoginReply", "ErrorCode", 99), 0)))
            });
        // The server announces the army id (the mock-server shortcut 0x2870)
        // and answers the novice record and the Alliance query; everything
        // else, like the startup burst, it ignores.
        using var game = new MockServer((opcode, _) => opcode switch
        {
            Protocol.Login => new[]
            {
                Protocol.Pack(Protocol.LoginAck, Protocol.Concat(
                    Protocol.FBytes(Protocol.LayoutField("MsgGS2CLLoginReply", "ServerVersion", 3), "mock-1.62.0"),
                    Protocol.FVarint(Protocol.LayoutField("MsgGS2CLLoginReply", "ErrorCode", 99), 0)))
            },
            Protocol.EnterGame => new[] { Protocol.Pack(0x2870, Protocol.FVarint(1, (1UL << 45) | 7)) },
            Protocol.NoviceRecord => new[]
            {
                Protocol.Pack(Protocol.NoviceRecordAck, Protocol.Concat(
                    Protocol.FVarint(Protocol.LayoutField("MsgGS2CLNoviceRecordReply", "GuideId", 1), 10112001),
                    Protocol.FVarint(Protocol.LayoutField("MsgGS2CLNoviceRecordReply", "ErrorCode", 99), 0)))
            },
            Protocol.GuildBaseInfoRequest => new[]
            {
                Protocol.Pack(Protocol.GuildBaseInfoReply,
                    Protocol.FVarint(Protocol.LayoutField("MsgGS2CLGuildBaseInfoReply", "ErrorCode", 99), 0))
            },
            _ => null
        });
        var capturePath = WriteCapture(login.Port);
        var events = new ConcurrentQueue<(string Kind, JsonObject? Data)>();
        var account = NewAccount(accountId, (kind, data) => events.Enqueue((kind, data)));
        try
        {
            var gate = (SemaphoreSlim)GetField(account, "_connectGate")!;
            var stopwatch = Stopwatch.StartNew();
            Invoke(account, "Enqueue", ConnectCommand(accountId, capturePath, $"127.0.0.1:{game.Port}"));

            Assert.True(
                WaitUntil(() => events.Any(entry => entry.Kind == "connection" && Flag(entry.Data, "connected")),
                    TimeSpan.FromSeconds(30)),
                "the account never came online; events: " + Describe(events));
            stopwatch.Stop();
            // LoginServer request, GameServer login, handshake (one quiet
            // second, novice record, half a second) and the short drain.
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15),
                $"connecting took {stopwatch.Elapsed.TotalSeconds:0.0} s");
            Assert.False(Flag(events.Last(entry => entry.Kind == "connection").Data, "already_connected"));

            // The connect slot belongs to the fleet again as soon as the session is up.
            Assert.True(WaitUntil(() => gate.CurrentCount == 1, TimeSpan.FromSeconds(5)),
                "the connect slot was not released");

            // Connecting an account that is already online says so instead of
            // staying silent (which left the interface waiting for a timeout).
            Invoke(account, "Enqueue", ConnectCommand(accountId, capturePath, $"127.0.0.1:{game.Port}"));
            Assert.True(
                WaitUntil(() => events.Any(entry => entry.Kind == "connection" && Flag(entry.Data, "already_connected")),
                    TimeSpan.FromSeconds(10)),
                "an already connected account was not reported; events: " + Describe(events));

            Invoke(account, "Enqueue", new BackendCommand { Action = "disconnect", Account = accountId });
            Assert.True(
                WaitUntil(() => events.Any(entry => entry.Kind == "connection" && entry.Data is not null &&
                                                    entry.Data.ContainsKey("connected") &&
                                                    !Flag(entry.Data, "connected")),
                    TimeSpan.FromSeconds(10)),
                "the disconnect was not reported; events: " + Describe(events));
            await game.ClientGone.Task.WaitAsync(TimeSpan.FromSeconds(10)); // the session's socket is closed
        }
        finally
        {
            Shutdown(account);
            File.Delete(capturePath);
        }
    }

    [Fact]
    public async Task Disconnect_DuringALoginRequestEndsItAtOnce()
    {
        using var concurrency = new EnvironmentVariable("DLS_CONNECT_CONCURRENCY", "1");
        using var routes = new OfflineLoginRoutes();
        const string accountId = "connect-cancel-end-to-end-test-account.json";
        var requestSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The route takes the login request and never answers it.
        using var login = new MockServer((_, _) =>
        {
            requestSeen.TrySetResult(true);
            return null;
        });
        var capturePath = WriteCapture(login.Port);
        var events = new ConcurrentQueue<(string Kind, JsonObject? Data)>();
        var account = NewAccount(accountId, (kind, data) => events.Enqueue((kind, data)));
        try
        {
            Invoke(account, "Enqueue", ConnectCommand(accountId, capturePath, "127.0.0.1:1"));
            await requestSeen.Task.WaitAsync(TimeSpan.FromSeconds(10)); // the connect is waiting for the reply

            // What the backend's command loop does for every disconnect
            // command it hands to an account.
            Invoke(account, "CancelPendingConnect");
            Invoke(account, "Enqueue", new BackendCommand { Action = "disconnect", Account = accountId });

            // The waiting connection is closed right away...
            await login.ClientGone.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(1500);

            // ...and the aborted connect reports nothing: no failure, and no
            // fallback to another LoginServer route.
            Assert.DoesNotContain(events, entry => entry.Kind == "error");
            Assert.DoesNotContain(events, entry => entry.Kind == "connection" && entry.Data is not null &&
                                                   entry.Data.ContainsKey("connected"));
            Assert.True(
                WaitUntil(() => ((SemaphoreSlim)GetField(account, "_connectGate")!).CurrentCount == 1,
                    TimeSpan.FromSeconds(5)),
                "the cancelled connect kept its slot");
        }
        finally
        {
            Shutdown(account);
            File.Delete(capturePath);
        }
    }

    // ---- packages -----------------------------------------------------------

    [Fact]
    public void UnpackPackage_FillsTheStatedSizeInOneAllocation()
    {
        // Incompressible bytes: the inflated output is read in several steps.
        var large = new byte[30_000];
        Random.Shared.NextBytes(large);
        var frames = new[]
        {
            Protocol.Pack(0x1001, large),
            Protocol.Pack(0x1002, new byte[] { 1, 2, 3 })
        };
        var body = Protocol.PackPackage(frames, compress: true)[Protocol.Header..];

        var unpacked = Protocol.UnpackPackage(body, out var meta);

        Assert.Equal(2, unpacked.Count);
        Assert.Equal(0x1001, unpacked[0].Opcode);
        Assert.Equal(large, unpacked[0].Body);
        Assert.Equal(new byte[] { 1, 2, 3 }, unpacked[1].Body);
        Assert.Equal(frames.Sum(frame => frame.Length), meta.UncompressedLen);
    }

    [Fact]
    public void UnpackPackage_WrongStatedSizeIsStillReported()
    {
        var frames = new[] { Protocol.Pack(0x1001, new byte[] { 1, 2, 3, 4 }) };
        var body = Protocol.PackPackage(frames, compress: true)[Protocol.Header..];

        // PkgHeader: payload length (2), frame count (2), flag (2), stated raw length (2).
        var stated = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6, 2), (ushort)(stated + 1));

        var error = Assert.Throws<ProtocolError>(() => Protocol.UnpackPackage(body, out _));
        Assert.Contains("header said", error.Message);
    }
}
