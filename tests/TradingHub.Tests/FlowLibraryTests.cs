using SkiaSharp;
using TradingHub.Charting;
using TradingHub.Charting.Rendering;
using TradingHub.Data;
using TradingHub.Feeds;
using TradingHub.Feeds.Derivatives;
using TradingHub.Feeds.Venues;
using TradingHub.Indicators;
using TradingHub.Indicators.Native;
using TradingHub.Market;
using static TradingHub.Tests.VenueFixtures;

namespace TradingHub.Tests;

/// <summary>Order-flow, book and derivatives library studies against deterministic fixtures (no network).</summary>
public sealed class FlowLibraryTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "th-flow-library-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static TradeProvenance From(string source, DataQuality quality = DataQuality.Raw) => new(quality, SourceIdentity: source);

    /// <summary>An aggregate of Binance Futures, Bybit linear and Binance Spot with deterministic prints per minute.</summary>
    private static (InstrumentData Data, AggregateFeed Feed, IDisposable[] Venues) Aggregate(Action<InstrumentData, Func<long>> fill)
    {
        var binance = new FakeVenue("binance-futures", "Binance Futures", "Binance", spot: false);
        var bybit = new FakeVenue("bybit-linear", "Bybit", "Bybit", spot: false);
        var spot = new FakeVenue("binance-spot", "Binance Spot", "Binance", spot: true);
        var feed = new AggregateFeed([binance, bybit, spot]);
        var instrument = new Instrument { Symbol = "BTCUSDT", FeedId = AggregateFeed.FeedId, TickSize = 0.1m, VolumeStep = 0.001m, BaseAsset = "BTC", QuoteAsset = "USDT" };
        var data = new InstrumentData(instrument, feed) { RecordLive = false };
        long id = 0;
        fill(data, () => ++id);
        return (data, feed, new IDisposable[] { binance, bybit, spot });
    }

    private static void Release((InstrumentData Data, AggregateFeed Feed, IDisposable[] Venues) fixture)
    {
        fixture.Data.Dispose();
        fixture.Feed.Dispose();
        foreach (var v in fixture.Venues) v.Dispose();
    }

    // ------------------------------------------------------------------ flow attribution and per-exchange column

    [Fact]
    public void Flow_bars_attribute_prints_by_market_keep_unknown_markets_unattributed_and_never_count_compact_packets_as_trades()
    {
        Assert.Equal(0, MarketFlowBar.Band(1000));
        Assert.Equal(2, MarketFlowBar.Band(80_000));
        Assert.Equal(7, MarketFlowBar.Band(9_000_000));
        var index = new Dictionary<string, int> { ["a"] = 0, ["b"] = 1 };
        var t = Start;
        var bar = MarketFlowBar.Build([
            new BarTrade(t, 100, 2, TradeSide.Buy, From("a")),
            new BarTrade(t, 100, 1, TradeSide.Sell, From("b")),
            new BarTrade(t, 100, 5, TradeSide.Buy, From("unknown-venue")),
            new BarTrade(t, 100, 7, TradeSide.Sell, From("a", DataQuality.Compact)),
            new BarTrade(t, 100, 9, TradeSide.Buy, From("a", DataQuality.Raw | DataQuality.InferredSide)),
            new BarTrade(t, 100, 3, TradeSide.None, From("b")),
        ], index, 2);
        Assert.True(bar.HasFlow);
        Assert.Equal((200m, 700m), (bar.BuyNotional[0], bar.SellNotional[0]));
        Assert.Equal(-100m, bar.Net(1));
        Assert.Equal(500m, bar.UnattributedBuy);
        Assert.Equal(3, bar.Trades);
        Assert.True(bar.HasCompact);
        Assert.Equal(200m + 500m, bar.SizeBuy[0]);

        var empty = MarketFlowBar.Build([], index, 2);
        Assert.False(empty.HasFlow);
        Assert.False(empty.HasIndividualPrints);
    }

    [Fact]
    public void Flow_by_exchange_ranks_exchanges_by_notional_with_spot_and_perpetual_merged_per_exchange_and_filtered()
    {
        var sources = new[]
        {
            new InstrumentSource("binance-futures", "Binance Futures", "Binance", false),
            new InstrumentSource("bybit-linear", "Bybit", "Bybit", false),
            new InstrumentSource("binance-spot", "Binance Spot", "Binance", true),
        };
        var index = sources.Select((s, i) => (s.Identity, i)).ToDictionary(x => x.Identity, x => x.i);
        var flow = MarketFlowBar.Build([
            new BarTrade(Start, 100, 10, TradeSide.Buy, From("bybit-linear")),
            new BarTrade(Start, 100, 4, TradeSide.Buy, From("binance-futures")),
            new BarTrade(Start, 100, 3, TradeSide.Sell, From("binance-spot")),
        ], index, 3);
        var ranked = FlowByExchange.Rank(sources, [flow], FlowByExchange.MarketFilter.Both);
        Assert.Equal(new[] { "Bybit", "Binance" }, ranked.Select(r => r.Name));
        Assert.Equal((400m, -300m), (ranked[1].NetPerpetual, ranked[1].NetSpot));
        var spotOnly = FlowByExchange.Rank(sources, [flow], FlowByExchange.MarketFilter.Spot);
        Assert.Equal("Binance", Assert.Single(spotOnly).Name);
    }

    [Fact]
    public void Window_ranking_kept_between_frames_equals_ranking_the_whole_window_to_the_last_decimal_digit()
    {
        var sources = new[]
        {
            new InstrumentSource("binance-futures", "Binance Futures", "Binance", false), new InstrumentSource("bybit-linear", "Bybit", "Bybit", false),
            new InstrumentSource("binance-spot", "Binance Spot", "Binance", true), new InstrumentSource("okx-swap", "OKX Swap", "OKX", false),
            new InstrumentSource("coinbase-spot", "Coinbase", "Coinbase", true),
        };
        var index = sources.Select((s, i) => (s.Identity, i)).ToDictionary(x => x.Identity, x => x.i);
        string[] markets = sources.Select(s => s.Identity).Append("unknown-venue").ToArray();
        var random = new Random(41);
        // notionals with up to 28 significant digits, so sums round and only the same order of additions gives the same decimal
        MarketFlowBar Bar() => MarketFlowBar.Build(Enumerable.Range(0, random.Next(0, 7)).Select(_ => new BarTrade(Start,
            random.Next(1, 99_999_999) + random.Next(0, 999_999_999) * 0.000_000_001m, random.Next(1, 9_999) + random.Next(0, 999_999_999) * 0.000_000_001m,
            random.Next(2) == 0 ? TradeSide.Buy : TradeSide.Sell, From(markets[random.Next(markets.Length)]))).ToList(), index, sources.Length);
        static string Text(IEnumerable<FlowByExchange.ExchangeRow> rows) =>
            string.Join("|", rows.Select(r => FormattableString.Invariant($"{r.Name}:{r.Gross}:{r.NetSpot}:{r.NetPerpetual}")));

        var flows = new List<MarketFlowBar> { Bar() };
        var ranking = new FlowByExchange.WindowRanking();
        int from = 0; var filter = FlowByExchange.MarketFilter.Both;
        for (int frame = 0; frame < 900; frame++)
        {
            if (random.Next(3) == 0) flows.Add(Bar()); // the forming bar closes and a new one forms
            else flows[^1] = Bar(); // more prints into the forming bar
            int end = flows.Count;
            // the window grows, slides with time, jumps when scrolled and its filter changes, as frames do
            from = frame switch
            {
                < 200 => 0,
                < 500 => Math.Max(0, end - 40),
                _ => random.Next(8) == 0 ? random.Next(0, end) : Math.Max(from, end - 60),
            };
            if (frame % 97 == 0) filter = (FlowByExchange.MarketFilter)(((int)filter + 1) % 3);
            if (frame == 700) { flows.RemoveRange(flows.Count - 5, 5); end = flows.Count; from = Math.Min(from, end - 1); } // a shorter history
            var (ranked, unattributed) = ranking.Rank(sources, filter, from, end, b => flows[b], b => b < flows.Count - 1);
            var window = flows.Skip(from).Take(end - from).ToList();
            Assert.Equal(Text(FlowByExchange.Rank(sources, window, filter)), Text(ranked));
            Assert.Equal(window.Sum(f => f.UnattributedBuy + f.UnattributedSell).ToString(System.Globalization.CultureInfo.InvariantCulture),
                unattributed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void Flow_by_exchange_ranking_at_every_frame_equals_ranking_the_whole_window()
    {
        FakeVenue[] venues =
        {
            new("binance-futures", "Binance Futures", "Binance", false), new("bybit-linear", "Bybit", "Bybit", false), new("binance-spot", "Binance Spot", "Binance", true),
            new("okx-swap", "OKX Swap", "OKX", false), new("coinbase-spot", "Coinbase", "Coinbase", true),
        };
        var feed = new AggregateFeed(venues);
        var instrument = new Instrument { Symbol = "BTCUSDT", FeedId = AggregateFeed.FeedId, TickSize = 0.1m, VolumeStep = 0.001m, BaseAsset = "BTC", QuoteAsset = "USDT" };
        var data = new InstrumentData(instrument, feed) { RecordLive = false };
        try
        {
            string[] markets = { "binance-futures", "bybit-linear", "binance-spot", "okx-swap", "coinbase-spot", "unknown-venue" };
            var random = new Random(23); long id = 0; int second = 0;
            Trade Next()
            {
                second += random.Next(5, 40);
                var side = random.Next(3) == 0 ? TradeSide.None : random.Next(2) == 0 ? TradeSide.Buy : TradeSide.Sell;
                // most prints go to a venue that changes every half hour, so the short windows re-rank as they slide
                int market = random.Next(10) < 6 ? second / 1800 % 5 : random.Next(markets.Length);
                return new Trade(++id, Start.AddSeconds(second), 80000 + random.Next(-5000, 5000) * 0.1m, random.Next(1, 40000) * 0.001m, side, From(markets[market]));
            }
            while (second < 26 * 3600) data.Trades.Add(Next()); // more than the 24-hour window of M5 bars
            using var model = new ChartModel(data, ChartPeriod.M5, new ChartSettings { TimeZoneId = "UTC", Style = ChartStyle.Candles });
            var studies = (from ranking in Enum.GetValues<FlowByExchange.RankWindow>()
                           from filter in Enum.GetValues<FlowByExchange.MarketFilter>()
                           select new FlowByExchange { Ranking = ranking, Markets = filter }).ToList();
            foreach (var study in studies) Assert.Null(model.AddIndicator(study, applyDefaultColors: false).Error);
            model.Viewport.BarWidth = 6;
            using var surface = SKSurface.Create(new SKImageInfo(1400, 1000));
            var frames = new System.Text.StringBuilder();
            for (int frame = 0; frame < 40; frame++)
            {
                // live prints into the forming bar, several new bars and the window start moving over the frames
                for (int k = 0; k < 9; k++) data.Trades.Add(Next());
                model.Update(); model.Update();
                new ChartRenderer().Render(surface.Canvas, model, 1400, 1000, new ChartRenderState());
                Assert.All(model.Indicators, slot => Assert.Null(slot.Error));
                foreach (var study in studies) frames.Append(string.Join(",", study.RankedExchanges)).Append('\n');
            }
            // the rankings drawn before the window totals were kept between frames
            Assert.Equal("F20B0A7E527BF893DFD39B08AFF49917B006486A3BAF391DAB54A082BA9DA661",
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(frames.ToString()))));
        }
        finally
        {
            data.Dispose(); feed.Dispose();
            foreach (var venue in venues) venue.Dispose();
        }
    }

    [Fact]
    public void Flow_studies_render_on_an_aggregate_chart_and_lamps_count_only_measured_prints()
    {
        var fixture = Aggregate((data, next) =>
        {
            string[] markets = { "binance-futures", "bybit-linear", "binance-spot" };
            for (int i = 0; i < 600; i++)
            {
                var time = Start.AddSeconds(i * 6);
                string source = markets[i % 3];
                var side = i % 3 == 0 ? TradeSide.Buy : i % 3 == 1 ? TradeSide.Sell : i % 2 == 0 ? TradeSide.Buy : TradeSide.Sell;
                data.Trades.Add(new Trade(next(), time, 80000 + i % 7, i % 20 == 0 ? 10 : 0.1m, side, From(source)));
            }
        });
        try
        {
            using var model = new ChartModel(fixture.Data, ChartPeriod.M1, new ChartSettings { TimeZoneId = "UTC", Style = ChartStyle.Candles });
            var flow = new FlowByExchange { Ranking = FlowByExchange.RankWindow.Visible };
            var stats = new BarStatsStrip { DeltaPercent = true, Trades = true, AverageTrade = true, DeltaRetail = true, DeltaWhales = true, CvdWhales = true, Imbalances = true, Stacked = true, Poc = true, Range = true, BookNet = true };
            foreach (var study in new Indicator[] { flow, stats, new SpotPerpetualDominance(), new PositioningNlNs(), new DecisionBoard(), new DeltaDeviationBands(), new VolumeConcentrationBubbles(), new FootprintImbalanceAlerts(),
                new PrintAbsorption { ThresholdNotional = 50_000 }, new TrappedTraders(), new HighlightsAndNotifications(), new LiquidityTracker(), new BookMirror(), new LiquidationLevels(),
                new LiquidityImbalanceOscillator(), new OrderBookPressure(), new LeverageLiquidationBands(), new EstimatedLiquidationMap(), new LiquidationBursts() })
                Assert.Null(model.AddIndicator(study, applyDefaultColors: false).Error);
            model.Update();
            model.Viewport.BarWidth = 30;
            using var surface = SKSurface.Create(new SKImageInfo(1400, 1000));
            new ChartRenderer().Render(surface.Canvas, model, 1400, 1000, new ChartRenderState());

            Assert.Equal(new[] { "Binance", "Bybit" }, flow.RankedExchanges);
            var (buy, sell, sizeBuy, sizeSell) = flow.LampTotals(Start.AddSeconds(599 * 6));
            Assert.True(buy[3] > 0 && sell[3] > 0);
            Assert.True(buy[0] <= buy[3]);
            Assert.Equal(buy[3] + sell[3], sizeBuy.Sum() + sizeSell.Sum());

            var rows = stats.BuildRows(0, model.Series.Count - 1);
            var tradeRow = rows.Single(r => r.Name == "trades");
            Assert.Equal(10m, tradeRow.Value(0));
            Assert.Null(rows.Single(r => r.Name == "book net").Value(0)); // no recorded book: a gap, never zero
        }
        finally { Release(fixture); }
    }

    [Fact]
    public void Bar_statistics_count_diagonal_imbalances_and_stacks_and_leave_unmeasured_delta_empty()
    {
        var levels = new List<PriceVolumeInfo>
        {
            new(100) { Bid = 1, Ask = 0 }, new(101) { Bid = 1, Ask = 4 }, new(102) { Bid = 1, Ask = 4 }, new(103) { Bid = 1, Ask = 4 }, new(104) { Bid = 1, Ask = 1 },
        };
        var (imbalances, stacks) = BarStatsStrip.CountImbalances(levels, 3, 0, 3);
        Assert.Equal(3, imbalances);
        Assert.Equal(1, stacks);

        var instrument = new Instrument { Symbol = "STATS", FeedId = "fake", TickSize = 1, VolumeStep = 1 };
        using var feed = new SimulatedFeed();
        using var data = new InstrumentData(instrument, feed) { RecordLive = false };
        data.Trades.Add(new Trade(1, Start, 100, 5, TradeSide.Buy));
        data.Trades.Add(new Trade(2, Start.AddMinutes(1), 101, 5, TradeSide.None));
        using var model = new ChartModel(data, ChartPeriod.M1, new ChartSettings { TimeZoneId = "UTC" });
        var strip = new BarStatsStrip();
        Assert.Null(model.AddIndicator(strip, applyDefaultColors: false).Error);
        var rows = strip.BuildRows(0, 1);
        Assert.Equal(5m, rows.Single(r => r.Name == "delta").Value(0));
        Assert.Null(rows.Single(r => r.Name == "delta").Value(1));
        Assert.Null(rows.Single(r => r.Name == "cvd").Value(1));
    }

    // ------------------------------------------------------------------ positioning (NL/NS)

    [Fact]
    public void Positioning_classifies_open_interest_change_by_aggressor_and_by_price_and_leaves_missing_open_interest_as_gaps()
    {
        Assert.Equal((5m, true), PositioningNlNs.ClassifyByDelta(5, 2));
        Assert.Equal((-5m, true), PositioningNlNs.ClassifyByDelta(5, -2));
        Assert.Equal((-3m, false), PositioningNlNs.ClassifyByDelta(-3, -1));
        Assert.Null(PositioningNlNs.ClassifyByDelta(0, 1));
        Assert.Equal(PositioningNlNs.Regime.NewLongs, PositioningNlNs.ClassifyByPrice(1, 1));
        Assert.Equal(PositioningNlNs.Regime.NewShorts, PositioningNlNs.ClassifyByPrice(1, -1));
        Assert.Equal(PositioningNlNs.Regime.ShortsCovering, PositioningNlNs.ClassifyByPrice(-1, 1));
        Assert.Equal(PositioningNlNs.Regime.LongsClosing, PositioningNlNs.ClassifyByPrice(-1, -1));

        var instrument = new Instrument { Symbol = "BTCUSDT", FeedId = "fake", TickSize = 0.1m, VolumeStep = 0.001m, BaseAsset = "BTC", QuoteAsset = "USDT" };
        using var feed = new SimulatedFeed();
        using var data = new InstrumentData(instrument, feed) { RecordLive = false };
        for (int i = 0; i < 4; i++) data.Trades.Add(new Trade(i + 1, Start.AddMinutes(i).AddSeconds(10), 100, 2, i == 2 ? TradeSide.Sell : TradeSide.Buy));
        using var model = new ChartModel(data, ChartPeriod.M1, new ChartSettings { TimeZoneId = "UTC" });
        var study = new PositioningNlNs();
        // Open interest observed mid-bar for bars 0..2 only (each venue contributes half).
        var samples = new[] { (Start.AddSeconds(-30), 50m), (Start.AddSeconds(30), 55m), (Start.AddSeconds(90), 52m), (Start.AddSeconds(150), 60m) };
        study.Derivatives.SetOpenInterest(DerivativesData.Binance, samples);
        study.Derivatives.SetOpenInterest(DerivativesData.Bybit, samples);
        Assert.Null(model.AddIndicator(study, applyDefaultColors: false).Error);
        var bars = Assert.IsType<OptionalValueDataSeries>(study.DataSeries[0]);
        var line = Assert.IsType<OptionalValueDataSeries>(study.DataSeries[1]);
        Assert.Equal(10m, bars[0]);   // OI +10 with net buying: new longs
        Assert.Equal(6m, bars[1]);    // OI −6 with net buying: shorts covering (signed by the aggressor, faint)
        Assert.Equal(-16m, bars[2]);  // OI +16 with net selling: new shorts
        Assert.Equal(0m, line[2]);
        Assert.True(bars.IsAvailable(3)); // OI flat across the forming bar: a real zero, not a gap
        Assert.Equal(0m, bars[3]);
        Assert.Null(study.Derivatives.OpenInterestAt(Start.AddMinutes(30))); // stale beyond ten minutes: unknown
    }

    // ------------------------------------------------------------------ book studies

    private static DepthUpdate Book(DateTime at, (long Ticks, decimal Size)[] bids, (long Ticks, decimal Size)[] asks) => new()
    {
        Snapshot = new DepthSnapshot(bids.Select(b => new BookLevel(b.Ticks, b.Size)).ToArray(), asks.Select(a => new BookLevel(a.Ticks, a.Size)).ToArray(), at),
        ProviderId = "fake", Venue = "venue-a", ReceivedAt = at, Sequence = 1, IsFullRefresh = true, Coverage = DepthCoverage.ReceivedChanges,
    };

    [Fact]
    public void Liquidity_tracker_weighs_by_distance_and_mirror_sums_bands()
    {
        // Ticks of 0.1: best bid 80000.0, a second level 10 bp lower (800 ticks) weighs one half with a 10 bp half-life.
        var book = Book(Start, [(800000, 12.5m), (799200, 12.5m)], [(800001, 12.5m)]).Snapshot;
        var (bid, ask, available) = LiquidityTracker.Measure(book, 0.1m, 10, 0, 0, false);
        Assert.True(available);
        Assert.InRange(bid, 1_499_000m, 1_501_000m);
        Assert.InRange(ask, 999_000m, 1_001_000m);
        Assert.Equal(0m, LiquidityTracker.Measure(book, 0.1m, 10, 2_000_000, 0, false).Bid);
        Assert.False(LiquidityTracker.Measure(new DepthSnapshot([new BookLevel(1, 1)], [], Start), 0.1m, 10, 0, 0, false).Available);

        var levels = new[] { (80000m, 1m), (79990m, 2m), (80010m, 0.5m) };
        Assert.Equal(3m, BookMirror.Sum(levels, 79980, 80000).Size);
    }

    [Fact]
    public void Book_imbalance_oscillator_and_pressure_use_recorded_snapshots_and_bars_without_a_book_are_gaps()
    {
        var book = Book(Start, [(1000, 6), (985, 4)], [(1001, 2), (1020, 8)]).Snapshot;
        Assert.Equal(50m, LiquidityImbalanceOscillator.Imbalance(book, 0, 1)); // within 1 %: bids 6 vs asks 2
        var pressure = OrderBookPressure.Pressure(book);
        Assert.Null(pressure[0]);
        Assert.Equal(0.5m, pressure[1]);
        Assert.Equal(-1m / 3, pressure[2]); // 1–2.5 %: bids 4 vs asks 8
        Assert.Equal((1980m, 2020m), LeverageLiquidationBands.Prices(2000, 100));

        var instrument = new Instrument { Symbol = "BOOK", FeedId = "fake", TickSize = 1, VolumeStep = 1 };
        using var feed = new SimulatedFeed();
        using var data = new InstrumentData(instrument, feed) { RecordLive = false };
        for (int i = 0; i < 3; i++) data.Trades.Add(new Trade(i + 1, Start.AddMinutes(i), 1000, 1, TradeSide.Buy));
        data.DepthHistory.Start(_root, new(), Start.AddMinutes(3));
        var id = Guid.NewGuid();
        data.DepthHistory.Apply(new(Start, Start.AddMinutes(3), [new DepthSample(id, 1, Book(Start.AddSeconds(5), [(1000, 6)], [(1001, 2)]))], null));
        using var model = new ChartModel(data, ChartPeriod.M1, new ChartSettings { TimeZoneId = "UTC" });
        var oscillator = new LiquidityImbalanceOscillator { From = LiquidityImbalanceOscillator.DepthFrom.P0, To = LiquidityImbalanceOscillator.DepthTo.P1, Smooth = 1 };
        var tracker = new LiquidityTracker();
        Assert.Null(model.AddIndicator(oscillator, applyDefaultColors: false).Error);
        Assert.Null(model.AddIndicator(tracker, applyDefaultColors: false).Error);
        var series = Assert.IsType<OptionalValueDataSeries>(oscillator.DataSeries[0]);
        Assert.Equal(50m, series[0]);
        Assert.False(series.IsAvailable(1));
        Assert.False(Assert.IsType<OptionalValueDataSeries>(tracker.DataSeries[0]).IsAvailable(2));
    }

    // ------------------------------------------------------------------ third-party liquidation levels

    private const string LevelsJson = """{"v":2,"coin":"BTC","attribution":"Powered by HyperTracker","snapshot":{"asOf":1793840368498},"mark":80500.0,"positions":3,"step":10.0,"bins":[[8000,100,50,0,0,2,0,120,0],[8040,0,0,300,0,0,1,0,300],[8100,0,0,700,100,0,2,0,600]]}""";

    [Fact]
    public void Third_party_liquidation_levels_parse_the_published_format_and_drop_levels_price_traded_through()
    {
        var snapshot = LiquidationLevelsService.Parse(LevelsJson, Start)!;
        Assert.Equal(3, snapshot.Bins.Count);
        Assert.Equal((80000m, 150m), (snapshot.Bins[0].Price, snapshot.Bins[0].LongNotional));
        Assert.Equal("Powered by HyperTracker", snapshot.Attribution);
        var left = LiquidationLevelsService.Remaining(snapshot, 80005, 80450);
        Assert.DoesNotContain(left, b => b.Price == 80000);
        Assert.DoesNotContain(left, b => b.Price == 80400);
        Assert.Contains(left, b => b.Price == 81000 && b.ShortNotional == 800);
        Assert.Null(LiquidationLevelsService.Parse("""{"v":1}""", Start));
        Assert.True(LiquidationLevelsService.Supports("BTC", "BTCUSDT"));
        Assert.False(LiquidationLevelsService.Supports("ETH", "ETHUSDT"));
    }

    [Fact]
    public async Task Third_party_liquidation_levels_are_rate_limited_keep_the_last_snapshot_on_failure_and_are_off_by_default()
    {
        Assert.False(new TradingHub.App.Services.AppSettings().ThirdPartyLiquidationLevels);
        int calls = 0;
        bool fail = false;
        using var handler = new Http((request, _) =>
        {
            calls++;
            Assert.Equal(LiquidationLevelsService.DefaultEndpoint, request.RequestUri);
            Assert.Null(request.Headers.Authorization);
            return fail ? new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) : Json(LevelsJson);
        });
        var now = Start;
        using var service = new LiquidationLevelsService(new HttpClient(handler), ownsHttp: true, utcNow: () => now);
        var first = await service.RefreshAsync(CancellationToken.None);
        Assert.NotNull(first.Snapshot);
        Assert.Equal(1, calls);
        await service.RefreshAsync(CancellationToken.None);
        Assert.Equal(1, calls); // within the minimum refresh interval
        now += LiquidationLevelsService.MinimumRefresh;
        fail = true;
        var failed = await service.RefreshAsync(CancellationToken.None);
        Assert.Equal(2, calls);
        Assert.Same(first.Snapshot, failed.Snapshot);
        Assert.Contains("503", failed.Message);
    }

    // ------------------------------------------------------------------ stand-out heuristics and notifications

    [Fact]
    public void Absorption_trapped_traders_and_the_stand_out_rule()
    {
        var trades = new List<BarTrade>();
        // Thirty sells of 0.2 at 80000 within 6 ms: 480k absorbed by the bid; scattered buys elsewhere.
        var raw = new TradeProvenance(DataQuality.Raw);
        for (int i = 0; i < 30; i++) trades.Add(new BarTrade(Start.AddTicks(i * 2000), 80000m, 0.2m, TradeSide.Sell, raw));
        for (int i = 0; i < 10; i++) trades.Add(new BarTrade(Start.AddSeconds(1 + i), 80001m, 0.1m, TradeSide.Buy, raw));
        trades.Add(new BarTrade(Start, 80000m, 50m, TradeSide.Sell, new TradeProvenance(DataQuality.Compact))); // packets are not prints
        var marks = PrintAbsorption.Find(trades.OrderBy(t => t.Time).ToList(), 10, 250_000);
        var mark = Assert.Single(marks);
        Assert.False(mark.AggressorBuy);
        Assert.Equal(480_000m, mark.Notional);

        var levels = new List<PriceVolumeInfo>
        {
            new(100) { Bid = 5, Ask = 1 }, new(101) { Bid = 5, Ask = 1 }, new(102) { Bid = 4, Ask = 2 }, new(103) { Bid = 1, Ask = 9 }, new(104) { Bid = 1, Ask = 8 },
        };
        var (net, average, other) = TrappedTraders.Wick(levels, 103, 104, true);
        Assert.Equal(15m, net);
        Assert.True(net > other);
        Assert.InRange(average, 103m, 104m);

        var values = Enumerable.Range(0, 80).Select(i => i == 79 ? 100.0 : 10 + i % 3).ToArray();
        Assert.True(values[79] > StandOutRule.Threshold(i => values[i], 79, 72, 2));
        Assert.Null(StandOutRule.Threshold(i => values[i], 5, 72, 2));
        // Missing values are skipped, not counted as zero.
        Assert.Null(StandOutRule.Threshold(i => i % 2 == 0 ? null : values[i], 20, 20, 2));
    }

    [Fact]
    public void Live_alert_gate_rejects_history_and_future_events_and_rate_limits()
    {
        var now = Start;
        var gate = new LiveAlertGate { Clock = () => now };
        Assert.False(gate.Allow(Start.AddMinutes(-5)));
        Assert.False(gate.Allow(Start.AddMinutes(1)));
        Assert.True(gate.Allow(Start));
        Assert.False(gate.Allow(Start)); // one per second
        for (int i = 1; i <= 3; i++) { now = Start.AddSeconds(i * 1.5); Assert.True(gate.Allow(now)); }
        now = Start.AddSeconds(6);
        Assert.False(gate.Allow(now)); // four per ten seconds
        now = Start.AddSeconds(12);
        Assert.True(gate.Allow(now));
    }

    [Fact]
    public void Absorption_notifications_fire_once_for_live_marks_and_never_for_loaded_history()
    {
        var instrument = new Instrument { Symbol = "BTCUSDT", FeedId = "fake", TickSize = 0.1m, VolumeStep = 0.001m };
        using var feed = new SimulatedFeed();
        using var data = new InstrumentData(instrument, feed) { RecordLive = false };
        long id = 0;
        for (int bar = 0; bar < 3; bar++)
            for (int i = 0; i < 30; i++)
                data.Trades.Add(new Trade(++id, Start.AddMinutes(bar).AddTicks(i * 2000), 80000m, 0.2m, TradeSide.Sell));
        using var model = new ChartModel(data, ChartPeriod.M1, new ChartSettings { TimeZoneId = "UTC" });
        var alerts = new List<AlertInfo>();
        model.AlertRaised += alerts.Add;
        var history = new PrintAbsorption { Notify = true, Clock = () => Start.AddDays(1) };
        Assert.Null(model.AddIndicator(history, applyDefaultColors: false).Error);
        Assert.Empty(alerts);
        var live = new PrintAbsorption { Notify = true, Clock = () => Start.AddMinutes(2).AddSeconds(1) };
        Assert.Null(model.AddIndicator(live, applyDefaultColors: false).Error);
        model.Update();
        model.Update();
        var alert = Assert.Single(alerts);
        Assert.Contains("80000", alert.Message);
    }

    // ------------------------------------------------------------------ order-flow library

    [Fact]
    public void Spot_versus_perpetual_dominance_scores_each_side_against_its_own_history_and_excludes_unattributed_prints()
    {
        var fixture = Aggregate((data, next) =>
        {
            for (int bar = 0; bar < 20; bar++)
            {
                var time = Start.AddMinutes(bar).AddSeconds(5);
                decimal spotSize = bar == 19 ? 30 : 1 + bar % 3, perpetualSize = 2 + bar % 2;
                data.Trades.Add(new Trade(next(), time, 100, spotSize, TradeSide.Buy, From("binance-spot")));
                data.Trades.Add(new Trade(next(), time, 100, perpetualSize, TradeSide.Sell, From("bybit-linear")));
                data.Trades.Add(new Trade(next(), time, 100, 50, TradeSide.Buy, From("other-venue")));
            }
        });
        try
        {
            using var model = new ChartModel(fixture.Data, ChartPeriod.M1, new ChartSettings { TimeZoneId = "UTC" });
            var study = new SpotPerpetualDominance { Unit = SpotPerpetualDominance.DominanceUnit.Base };
            Assert.Null(model.AddIndicator(study, applyDefaultColors: false).Error);
            Assert.Equal((30m, -3m), study.Deltas(19)); // the 50-lot print of an unknown market is not on either side
            var spot = Assert.IsType<OptionalValueDataSeries>(study.DataSeries[1]);
            Assert.False(spot.IsAvailable(11)); // fewer than twelve preceding bars
            Assert.True(spot.IsAvailable(12));
            Assert.True(spot[19] > 10);
            Assert.Equal("", study.Status);
        }
        finally { Release(fixture); }
    }

    [Fact]
    public void Footprint_stacks_volume_tiers_deviation_bands_and_decision_board_without_data()
    {
        var rows = FootprintImbalanceAlerts.Rows([new(100) { Bid = 1, Ask = 0 }, new(101) { Bid = 1, Ask = 4 }, new(102) { Bid = 1, Ask = 4 }, new(103) { Bid = 1, Ask = 4 }], 1);
        Assert.Equal((3, 3), FootprintImbalanceAlerts.Longest(rows, true, FootprintImbalanceAlerts.ImbalanceMethod.Diagonal, 3, 0, true));
        Assert.Equal(0, FootprintImbalanceAlerts.Longest(rows, false, FootprintImbalanceAlerts.ImbalanceMethod.Diagonal, 3, 0, true).Length);
        Assert.Equal(3, FootprintImbalanceAlerts.Longest(rows, true, FootprintImbalanceAlerts.ImbalanceMethod.Horizontal, 3, 0, true).Length);

        var preceding = Enumerable.Range(0, 50).Select(i => 10m + i % 2).ToList();
        Assert.Equal(3, VolumeConcentrationBubbles.Tier(20, preceding, 1.5m, 2.5m, 3.5m));
        Assert.Equal(0, VolumeConcentrationBubbles.Tier(10.5m, preceding, 1.5m, 2.5m, 3.5m));
        Assert.Equal(1.0, DeltaDeviationBands.Deviation([1m, 3m]));
        Assert.Null(DeltaDeviationBands.Deviation([1m]));

        var instrument = new Instrument { Symbol = "BOARD", FeedId = "fake", TickSize = 1, VolumeStep = 1 };
        using var feed = new SimulatedFeed();
        using var data = new InstrumentData(instrument, feed) { RecordLive = false };
        for (int i = 0; i < 80; i++) data.Trades.Add(new Trade(i + 1, Start.AddMinutes(i), 100 + i, 1 + i % 3, TradeSide.Buy));
        using var model = new ChartModel(data, ChartPeriod.M1, new ChartSettings { TimeZoneId = "UTC" });
        var board = new DecisionBoard();
        Assert.Null(model.AddIndicator(board, applyDefaultColors: false).Error);
        var result = board.Evaluate(79);
        Assert.Equal(1, result.Signs[0]); // rising closes above the EMA
        Assert.Equal(1, result.Signs[3]); // all measured flow is buying
        Assert.Null(result.Signs[4]);     // no open interest: does not count
        Assert.Null(result.Signs[5]);     // no observed liquidations: does not count
        Assert.Equal("—", result.Readings[4]);
    }

    // ------------------------------------------------------------------ derivatives estimates

    [Fact]
    public void Estimated_liquidation_map_spreads_new_open_interest_by_aggressor_share_and_removes_traversed_levels()
    {
        var bars = new List<EstimatedLiquidationMap.Entry>
        {
            new(101, 99, 100, 10, 10, 2),      // all buyers opened 2: long levels only
            new(101, 99, 100, 10, null, 5),    // unmeasured delta: skipped
            new(101, 99, 100, 10, 0, null),    // no open interest: skipped
            new(100.5m, 99.5m, 100, 10, -10, 4), // all sellers opened 4: short levels only
        };
        var map = EstimatedLiquidationMap.Estimate(bars, 100, 12, 240, 0.5m);
        Assert.Equal((2, 2), (map.Used, map.Skipped));
        decimal Above() => map.Rows.Select((v, k) => (v, k)).Where(x => map.Low + (x.k + 0.5m) * map.Step > 100).Sum(x => x.v);
        decimal Below() => map.Rows.Select((v, k) => (v, k)).Where(x => map.Low + (x.k + 0.5m) * map.Step < 100).Sum(x => x.v);
        Assert.True(Above() > 0);
        Assert.True(Below() > 0);
        // A later low at 90 liquidates every first-bar long level above it (5×: 80.5; 10×: 90.5 is traversed).
        bars.Add(new(100, 90, 95, 10, 0, 0));
        var traversed = EstimatedLiquidationMap.Estimate(bars, 95, 12, 240, 0.5m);
        Assert.True(traversed.Rows.Sum() < map.Rows.Sum());

        double?[] totals = Enumerable.Range(0, 30).Select(i => i == 29 ? 100.0 : i % 4 == 0 ? (double?)null : 10 + i % 3).ToArray();
        Assert.True(LiquidationBursts.BurstScore(i => totals[i], 29, 28) > 3);
        Assert.Null(LiquidationBursts.BurstScore(i => totals[i], 10, 10));
    }

    // ------------------------------------------------------------------ big trades extensions

    [Fact]
    public void Big_trades_fixed_threshold_can_be_notional_and_each_bar_can_keep_only_its_largest_orders()
    {
        var instrument = new Instrument { Symbol = "BIG", FeedId = "sim", TickSize = 1, VolumeStep = 1 };
        using var feed = new SimulatedFeed();
        using var data = new InstrumentData(instrument, feed) { RecordLive = false };
        data.Trades.Add(new Trade(1, Start, 100, 5, TradeSide.Buy));               // 500 notional
        data.Trades.Add(new Trade(2, Start.AddSeconds(1), 1000, 2, TradeSide.Sell)); // 2000 notional
        data.Trades.Add(new Trade(3, Start.AddSeconds(2), 1000, 3, TradeSide.Buy));  // 3000 notional
        using var model = new ChartModel(data, ChartPeriod.M1, new ChartSettings());
        var byNotional = new BigTrades { Mode = BigTrades.ThresholdMode.Fixed, Unit = BigTrades.SizeUnit.Notional, MinVolume = 1500 };
        var byBase = new BigTrades { Mode = BigTrades.ThresholdMode.Fixed, MinVolume = 3 };
        Assert.Null(model.AddIndicator(byNotional, applyDefaultColors: false).Error);
        Assert.Null(model.AddIndicator(byBase, applyDefaultColors: false).Error);
        model.Update();
        Assert.Equal(2, byNotional.BubbleCount); // the 5-lot at 100 is large in size but small in notional
        Assert.Equal(2, byBase.BubbleCount);     // sizes 5 and 3
        byNotional.MaxPerBar = 1;
        Assert.Equal(3m, Assert.Single(byNotional.VisibleBubbles(0, 0)).Volume);
    }

    [Fact]
    public void Background_posts_to_the_chart_while_it_drains_run_exactly_once_and_never_as_a_null_action()
    {
        // Studies post DoActionInGuiThread work from Task.Run threads while Update drains the queue on the UI thread.
        var instrument = new Instrument { Symbol = "POSTS", FeedId = "sim", TickSize = 1, VolumeStep = 1 };
        using var feed = new SimulatedFeed();
        using var data = new InstrumentData(instrument, feed) { RecordLive = false };
        data.Trades.Add(new Trade(1, Start, 100, 1, TradeSide.Buy));
        using var model = new ChartModel(data, ChartPeriod.M1, new ChartSettings());
        var errors = new List<string>();
        void Capture(TradingHub.Common.Logging.LogEntry e) { if (e.Message?.StartsWith("Deferred action error", StringComparison.Ordinal) == true) lock (errors) errors.Add(e.Message); }
        TradingHub.Common.Logging.Log.Entry += Capture;
        try
        {
            const int producers = 4, each = 20_000;
            int executed = 0;
            var posting = Enumerable.Range(0, producers).Select(_ => Task.Run(() =>
            {
                for (int i = 0; i < each; i++) model.BeginInvoke(() => Interlocked.Increment(ref executed));
            })).ToArray();
            while (!Task.WhenAll(posting).IsCompleted) model.Update();
            model.Update();
            Assert.Equal(producers * each, executed);
            Assert.Empty(errors);
        }
        finally { TradingHub.Common.Logging.Log.Entry -= Capture; }
    }

    [Fact]
    public void Notional_uses_the_contract_multiplier_for_futures()
    {
        var index = new Dictionary<string, int>();
        var flow = MarketFlowBar.Build([new BarTrade(Start, 5000, 2, TradeSide.Buy, From("es"))], index, 0, pointValue: 50);
        Assert.Equal(500_000m, flow.UnattributedBuy); // 2 contracts × 5,000 × $50
        Assert.Equal(5, MarketFlowBar.Band(500_000m)); // the 500K–1M band, not the under-25K band of price × size
        var raw = new TradeProvenance(DataQuality.Raw);
        var prints = Enumerable.Range(0, 3).Select(i => new BarTrade(Start.AddTicks(i * 1000), 5000m, 1m, TradeSide.Sell, raw)).ToList();
        Assert.Empty(PrintAbsorption.Find(prints, 10, 100_000));
        Assert.Equal(750_000m, Assert.Single(PrintAbsorption.Find(prints, 10, 100_000, pointValue: 50)).Notional);
        Assert.Equal(10_000m * 50, BookMirror.Sum([(5000m, 2m)], 4999, 5001, 50).Notional);

        var futures = new Instrument { Symbol = "ESZ6", FeedId = "sim", TickSize = 0.25m, VolumeStep = 1, PointValue = 50 };
        using var feed = new SimulatedFeed();
        using var data = new InstrumentData(futures, feed) { RecordLive = false };
        data.Trades.Add(new Trade(1, Start, 5000, 2, TradeSide.Buy));               // 500,000 notional with the multiplier
        data.Trades.Add(new Trade(2, Start.AddSeconds(1), 5000, 1, TradeSide.Sell)); // 250,000
        using var model = new ChartModel(data, ChartPeriod.M1, new ChartSettings());
        var big = new BigTrades { Mode = BigTrades.ThresholdMode.Fixed, Unit = BigTrades.SizeUnit.Notional, MinVolume = 300_000 };
        Assert.Null(model.AddIndicator(big, applyDefaultColors: false).Error);
        model.Update();
        Assert.Equal(50m, model.InstrumentInfo.PointValue);
        Assert.Equal(1, big.BubbleCount); // price × size alone (10,000) would pass nothing
    }

    [Fact]
    public void Third_party_levels_parse_the_live_service_shape_with_its_extra_fields()
    {
        // Shape observed from levels.hiverust.dev on 2026-11-15 (HTTP 200, v2, 2,836 bins), truncated to three bins.
        const string live = """{"v":2,"coin":"BTC","venue":"hyperliquid","attribution":"Powered by HyperTracker","snapshot":{"id":"f12ed372","asOf":1794749320441,"createdAt":1794751420441,"completedAt":1794751552827,"fetchedAt":1794752236940},"mark":65419.5,"positions":36863,"withLiquidation":32499,"longSize":19635.1485,"shortSize":19635.1485,"step":10.0,"bins":[[4906,2435,276,0,0,3,0,2253,0],[4907,71,20892,0,0,3,0,20892,0],[6600,0,0,5000,1500,0,2,0,4000]],"beyond":{"longUsd":242258515,"shortUsd":1839556359}}""";
        var snapshot = LiquidationLevelsService.Parse(live, Start)!;
        Assert.Equal(3, snapshot.Bins.Count);
        Assert.Equal((49060m, 2711m), (snapshot.Bins[0].Price, snapshot.Bins[0].LongNotional));
        Assert.Equal(20892m, snapshot.Bins[1].LargestLong);
        Assert.Equal((66000m, 6500m), (snapshot.Bins[2].Price, snapshot.Bins[2].ShortNotional));
        Assert.Equal(65419.5m, snapshot.Mark);
        Assert.Equal(36863, snapshot.Positions);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1794749320441).UtcDateTime, snapshot.AsOfUtc);
    }

    // ------------------------------------------------------------------ fixtures

    private sealed class FakeVenue(string id, string name, string venue, bool spot) : IMarketDataFeed, ICryptoVenue
    {
        public string Id => id;
        public string DisplayName => name;
        public string Venue => venue;
        public bool IsSpot => spot;
        public bool SupportsHistory => false;
        public bool IsLive => false;
        public Task<IReadOnlyList<Instrument>> GetInstrumentsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Instrument>>([new Instrument { Symbol = "BTCUSDT", FeedId = id, TickSize = 0.1m, VolumeStep = 0.001m, BaseAsset = "BTC", QuoteAsset = "USDT" }]);
        public Task LoadTradesAsync(Instrument instrument, DateTime fromUtc, DateTime toUtc, long? fromId,
            Func<IReadOnlyList<Trade>, bool> onBatch, IProgress<double>? progress, CancellationToken ct) => Task.CompletedTask;
        public IDisposable Subscribe(Instrument instrument, IMarketDataSink sink) => new Subscription();
        public void Dispose() { }
        private sealed class Subscription : IDisposable { public void Dispose() { } }
    }
}
