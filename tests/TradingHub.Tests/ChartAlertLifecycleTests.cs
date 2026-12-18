using TradingHub.App.Services;
using TradingHub.App.Views;
using TradingHub.Charting;
using TradingHub.Data;
using TradingHub.Feeds;
using TradingHub.Market;

namespace TradingHub.Tests;

/// <summary>Chart alerts across rebuilds in the same tick as a close, parked alerts across indicator changes, and the opening status.</summary>
public sealed class ChartAlertLifecycleTests
{
    /// <summary>Bars 0..29 alternate 110 / 100; bar 29 is forming at 100.</summary>
    private static AlertTape History()
    {
        var tape = new AlertTape();
        for (int m = 0; m < 30; m++) tape.At(m, m % 2 == 0 ? 110 : 100);
        return tape;
    }

    /// <summary>A print that lands without a model update: the same UI tick then rebuilds the candles.</summary>
    private static void Arrive(InstrumentData data, long id, DateTime time, decimal price, decimal volume = 1) =>
        data.Trades.Add(new Trade(id, time, price, volume, TradeSide.Buy));

    private static void Rebuild(AlertTape tape, string how)
    {
        var m = tape.Model;
        switch (how)
        {
            case "correction": // an older print arrives in the batch: aggregation rebuilds the candles
                var trades = Enumerable.Range(0, tape.Data.Trades.Count).Select(tape.Data.Trades.Get).ToList();
                var older = Enumerable.Range(0, 5).Select(i => new Trade(20_000 + i, AlertTape.T0.AddHours(-1).AddMinutes(i), 100, 1, TradeSide.Buy));
                tape.Data.Trades.Replace(older.Concat(trades));
                break;
            case "history": // what HistoryLoaded does
                m.Rebuild();
                break;
            default: // the timeframe changes
                m.SetPeriod(ChartPeriod.M5);
                break;
        }

        m.Update();
        Assert.False(m.IsAggregating);
    }

    [Theory]
    [InlineData("correction")]
    [InlineData("history")]
    [InlineData("timeframe")]
    public void A_bar_closing_in_the_same_tick_as_a_rebuild_is_checked_once(string how)
    {
        using var tape = History();
        var m = tape.Model;
        var onClose = new ChartAlert { Condition = ChartAlertCondition.Crossing, Right = ChartAlertOperand.Fixed(105), Trigger = ChartAlertTrigger.OncePerBarClose };
        m.Alerts.Add(onClose);
        Assert.Empty(tape.Evaluate()); // armed on the 00:29 minute, forming at 100 after 00:28 closed at 110

        // the 00:30 print closes 00:29 (and, on five minutes, 00:25) in the tick that rebuilds the candles
        long generation = m.HistoryGeneration;
        Arrive(tape.Data, 10_000, AlertTape.T0.AddMinutes(30), 100);
        Rebuild(tape, how);
        Assert.NotEqual(generation, m.HistoryGeneration);
        var closed = how == "timeframe" ? AlertTape.T0.AddMinutes(25) : AlertTape.T0.AddMinutes(29); // crossed down from 110
        var fired = Assert.Single(tape.Evaluate());
        Assert.Same(onClose, fired.Alert);
        Assert.Equal($"chart:{onClose.Id}:{closed.Ticks}", fired.EventId);

        // checked once: neither the next look nor another rebuild checks it again, and the bars before it stay history
        Assert.Empty(tape.Evaluate());
        m.Rebuild();
        Assert.Empty(tape.Evaluate());
    }

    [Theory]
    [InlineData(100, true)] // below 105 when it armed: closing above enters the state
    [InlineData(110, false)] // already above when it armed: closing above is no transition
    public void A_level_close_in_the_same_tick_as_a_rebuild_compares_with_the_state_its_last_look_recorded(decimal armedAt, bool fires)
    {
        using var tape = History();
        var m = tape.Model;
        tape.At(29, armedAt, 10);
        var above = new ChartAlert { Condition = ChartAlertCondition.GreaterThan, Right = ChartAlertOperand.Fixed(105), Trigger = ChartAlertTrigger.OncePerBarClose };
        m.Alerts.Add(above);
        Assert.Empty(tape.Evaluate());

        Arrive(tape.Data, 10_000, AlertTape.T0.AddMinutes(29).AddSeconds(30), 110);
        Arrive(tape.Data, 10_001, AlertTape.T0.AddMinutes(30), 110); // 00:29 closed at 110
        Rebuild(tape, "history");
        var fired = tape.Evaluate().Select(f => f.EventId).ToList();
        Assert.Equal(fires ? new[] { $"chart:{above.Id}:{AlertTape.T0.AddMinutes(29).Ticks}" } : Array.Empty<string>(), fired);
    }

    [Fact]
    public void Bars_sharing_the_time_of_the_last_look_are_told_apart_after_a_rebuild()
    {
        using var tape = new ChartReviewTape("Volume4");
        var onClose = new ChartAlert { Condition = ChartAlertCondition.Crossing, Right = ChartAlertOperand.Fixed(105), Trigger = ChartAlertTrigger.OncePerBarClose };
        tape.Model.Alerts.Add(onClose);
        tape.Print(0, 100, 4).Print(1, 100, 4).Print(2, 110, 2); // bar 2 (2 s) forming at 110
        Assert.Empty(tape.Evaluate());

        // more prints at 2 s fill bar 2 and open bar 3 at the same time, in the tick that rebuilds the candles
        Arrive(tape.Data, 1_000, ChartReviewTape.At(2), 110, 2);
        Arrive(tape.Data, 1_001, ChartReviewTape.At(2), 100, 1);
        tape.Model.Rebuild();
        Assert.Equal(4, tape.Model.Series.Count);
        Assert.Equal(new[] { $"chart:{onClose.Id}:{ChartReviewTape.At(2).Ticks}" }, tape.Evaluate()); // bar 2 crossed up from 100
        tape.Model.Rebuild();
        Assert.Empty(tape.Evaluate());
    }

    private static ChartAlert On(string indicator) => new()
    {
        Left = new ChartAlertOperand { Source = ChartAlertSource.Series, Indicator = indicator, Field = "Total", Label = "Total" },
        Condition = ChartAlertCondition.GreaterThan,
        Right = ChartAlertOperand.Fixed(100),
    };

    [Fact]
    public void Removing_an_indicator_updates_the_alerts_parked_for_other_instruments()
    {
        using var tape = History();
        var m = tape.Model;
        var first = m.AddIndicator(new ChartReviewRunningVolume());
        var second = m.AddIndicator(new ChartReviewRunningVolume());
        string firstKey = ChartAlertEngine.KeyOf(m, first), secondKey = ChartAlertEngine.KeyOf(m, second);
        var live = On(secondKey);
        var parkedOnFirst = On(firstKey);
        var parkedOnSecond = On(secondKey);
        m.Alerts.Add(live);
        m.ParkedAlerts["sim/BTC"] = new List<ChartAlert> { parkedOnFirst, parkedOnSecond };
        m.ParkedAlerts["sim/ETH"] = new List<ChartAlert> { On(firstKey) };

        m.RemoveIndicator(first);

        // as the chart's own alerts: those on the removed indicator go, those on the next one of its type follow it
        Assert.Equal(firstKey, live.Left.Indicator);
        Assert.Same(parkedOnSecond, Assert.Single(m.ParkedAlerts["sim/BTC"]));
        Assert.Equal(firstKey, parkedOnSecond.Left.Indicator);
        Assert.Same(second, ChartAlertEngine.SlotOf(m, parkedOnSecond.Left.Indicator!));
        Assert.False(m.ParkedAlerts.ContainsKey("sim/ETH")); // nothing left waiting for it
    }

    [Fact]
    public void Alerts_parked_for_other_instruments_follow_the_indicator_copies_of_a_switch()
    {
        var onFailed = On("A#0");
        var onShifted = On("A#1");
        var parked = new Dictionary<string, List<ChartAlert>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sim/BTC"] = new() { onFailed, onShifted },
            ["sim/SOL"] = new() { On("A#0") },
        };

        // ETH to XRP: the first A could not be copied, so the second A is now A#0
        var copied = new Dictionary<string, string?> { ["A#0"] = null, ["A#1"] = "A#0" };
        var xrp = Workspace.CarryChartAlerts(new List<ChartAlert>(), copied, true, "sim/ETH", "sim/XRP", parked);
        Assert.Equal((0, 0, 2), (xrp.Parked, xrp.Resumed, xrp.Lost));
        Assert.Same(onShifted, Assert.Single(parked["sim/BTC"]));
        Assert.Equal("A#0", onShifted.Left.Indicator);
        Assert.False(parked.ContainsKey("sim/SOL"));
    }

    [Fact]
    public void The_ready_line_does_not_replace_a_notice_the_opening_gave()
    {
        using var data = new InstrumentData(new Instrument { Symbol = "READY", FeedId = "sim", TickSize = 0.1m, VolumeStep = 1 }, new SimulatedFeed());
        data.Trades.Add(new Trade(1, AlertTape.T0, 100, 1, TradeSide.Buy));
        Assert.Null(TradingView.HistoryLoadedStatus("READY", data, TimeZoneInfo.Utc, notice: true));
        Assert.StartsWith("READY ready · 1 trades since ", TradingView.HistoryLoadedStatus("READY", data, TimeZoneInfo.Utc, notice: false));
    }
}
