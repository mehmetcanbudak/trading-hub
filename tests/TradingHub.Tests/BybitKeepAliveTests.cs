using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using TradingHub.Feeds;
using TradingHub.Feeds.Bybit;
using TradingHub.Market;
using static TradingHub.Tests.VenueFixtures;

namespace TradingHub.Tests;

/// <summary>The Bybit public socket's application keep-alive ping, against fixture sockets with a shortened interval.</summary>
public sealed class BybitKeepAliveTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private static readonly Instrument Btc = new() { Symbol = "BTCUSDT", FeedId = BybitFeed.LinearId, TickSize = 0.01m };

    private static HttpClient NoHttp() => new(new Http((_, _) => throw new InvalidOperationException("The keep-alive fixture makes no HTTP requests.")));

    [Fact]
    public async Task The_keep_alive_ping_is_sent_once_per_interval_while_the_socket_is_open()
    {
        var interval = TimeSpan.FromMilliseconds(300);
        var socket = new PingSocket();
        using var http = NoHttp();
        using var feed = new BybitFeed(http, connectWebSocket: (_, _) => Task.FromResult<WebSocket>(socket)) { PingInterval = interval };
        using var subscription = feed.Subscribe(Btc, new TradeSink());

        using var deadline = new CancellationTokenSource(Deadline);
        var subscribed = await socket.Sent.Reader.ReadAsync(deadline.Token);
        Assert.Contains("\"subscribe\"", subscribed.Frame, StringComparison.Ordinal);
        var pings = new List<(string Frame, TimeSpan At)>();
        for (int i = 0; i < 3; i++) pings.Add(await socket.Sent.Reader.ReadAsync(deadline.Token));

        Assert.All(pings, ping => Assert.Equal("{\"op\":\"ping\"}", ping.Frame));
        // Each ping waits a full interval after the previous frame; the margin absorbs coarse timer ticks, not early pings.
        var margin = TimeSpan.FromMilliseconds(50);
        var previous = subscribed.At;
        foreach (var ping in pings)
        {
            Assert.True(ping.At - previous >= interval - margin, $"A ping followed the previous frame after {(ping.At - previous).TotalMilliseconds:0} ms.");
            previous = ping.At;
        }
    }

    [Fact]
    public async Task A_ping_on_a_socket_that_just_closed_neither_faults_unobserved_nor_stops_the_feed()
    {
        var failure = new WebSocketException(WebSocketError.InvalidState, "The fixture socket closed under the keep-alive ping.");
        var unobserved = new ConcurrentQueue<AggregateException>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            // Process-wide event: only this test's failure counts, whatever other tests leave unobserved.
            if (e.Exception.Flatten().InnerExceptions.Any(error => ReferenceEquals(error, failure))) unobserved.Enqueue(e.Exception);
        }
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            var closing = new PingSocket(failure);
            var next = new PingSocket();
            var sockets = new ConcurrentQueue<PingSocket>([closing, next]);
            using var http = NoHttp();
            using var feed = new BybitFeed(http, connectWebSocket: (_, _) =>
                Task.FromResult<WebSocket>(sockets.TryDequeue(out var socket) ? socket : throw new InvalidOperationException("No further fixture socket.")))
            { PingInterval = TimeSpan.FromMilliseconds(50) };
            var sink = new TradeSink();
            using (feed.Subscribe(Btc, sink))
            {
                await closing.PingFailed.Task.WaitAsync(Deadline);
                // The receive loop owns the reconnect: the feed opens the next socket and keeps publishing.
                await next.Subscribed.Task.WaitAsync(Deadline);
                next.SendServer("""{"topic":"publicTrade.BTCUSDT","data":[{"T":1794700000000,"S":"Buy","p":"100.25","v":"2"}]}""");
                var trade = await sink.Trade.Task.WaitAsync(Deadline);
                Assert.Equal((100.25m, 2m), (trade.Price, trade.Volume));
            }

            // The finished ping task is unreachable; collecting it publishes its exception if nothing observed it.
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.Empty(unobserved);
        }
        finally { TaskScheduler.UnobservedTaskException -= OnUnobserved; }
    }

    private sealed class TradeSink : IMarketDataSink
    {
        public TaskCompletionSource<Trade> Trade { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void OnTrades(Instrument instrument, IReadOnlyList<Trade> trades)
        {
            if (trades.Count > 0) Trade.TrySetResult(trades[0]);
        }
        public void OnDepth(Instrument instrument, DepthUpdate update) { }
        public void OnStatus(Instrument instrument, FeedStatus status, string? message) { }
    }

    /// <summary>
    /// Records sent frames with their send time. With <c>pingFailure</c>, the first ping meets a socket the server has just
    /// closed: the state leaves Open, the pending receive gets the close frame and the send throws that exception.
    /// </summary>
    private sealed class PingSocket(Exception? pingFailure = null) : WebSocket
    {
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private readonly Channel<(byte[] Bytes, WebSocketMessageType Type)> _frames = Channel.CreateUnbounded<(byte[], WebSocketMessageType)>();
        private volatile WebSocketState _state = WebSocketState.Open;
        public Channel<(string Frame, TimeSpan At)> Sent { get; } = Channel.CreateUnbounded<(string, TimeSpan)>();
        public TaskCompletionSource Subscribed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PingFailed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void SendServer(string frame) => _frames.Writer.TryWrite((Encoding.UTF8.GetBytes(frame), WebSocketMessageType.Text));
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;
        public override void Abort() => _state = WebSocketState.Aborted;
        public override void Dispose() { _state = WebSocketState.Closed; _frames.Writer.TryComplete(); }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) { _state = WebSocketState.Closed; return Task.CompletedTask; }
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) { _state = WebSocketState.CloseSent; return Task.CompletedTask; }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            string frame = Encoding.UTF8.GetString(buffer);
            if (pingFailure != null && frame.Contains("\"ping\"", StringComparison.Ordinal))
            {
                _state = WebSocketState.Aborted;
                _frames.Writer.TryWrite((Array.Empty<byte>(), WebSocketMessageType.Close));
                PingFailed.TrySetResult();
                throw pingFailure;
            }
            Sent.Writer.TryWrite((frame, Clock.Elapsed));
            if (frame.Contains("\"subscribe\"", StringComparison.Ordinal)) Subscribed.TrySetResult();
            return Task.CompletedTask;
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            var frame = await _frames.Reader.ReadAsync(cancellationToken);
            if (frame.Type == WebSocketMessageType.Close && _state == WebSocketState.Open) _state = WebSocketState.CloseReceived;
            frame.Bytes.CopyTo(buffer.Array!, buffer.Offset);
            return new WebSocketReceiveResult(frame.Bytes.Length, frame.Type, true);
        }
    }
}
