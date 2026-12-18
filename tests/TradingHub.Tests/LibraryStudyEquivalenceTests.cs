using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using TradingHub.Charting;
using TradingHub.Data;
using TradingHub.Feeds;
using TradingHub.Indicators;
using TradingHub.Indicators.Native;
using TradingHub.Market;
using static TradingHub.Tests.LibraryStudyFixture;

namespace TradingHub.Tests;

/// <summary>
/// Pins everything the closed-bar library studies and the calendar/session studies sharing <c>StudyMath</c> publish on two
/// deterministic markets: a New York evening-session M5 market across the March daylight-saving change with two
/// synthetic-only (non-causal) bars, and a UTC H1 market across month and quarter ends. Each study runs with its
/// defaults and with every calculation flag flipped and every option moved one step, plus the <see cref="Configured"/>
/// settings. The digests were captured from the implementation before the closed-bar studies read their bars from the
/// chart and before the shared StudyMath calendar/session helpers, so any output change fails here.
/// </summary>
public class LibraryStudyEquivalenceTests
{
    private static readonly SessionSettings NewYorkEvening = new() { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York"), Start = TimeSpan.FromHours(18) };

    private static readonly Type[] OtherStudies =
    {
        typeof(SessionBackgrounds), typeof(KeyLevels), typeof(MultiPeriodVwap), typeof(PriorClosingVwap), typeof(RollingVwap), typeof(TimedSessionVwap),
        typeof(VwapSuite), typeof(HtfStructure), typeof(DoubleInsideDay), typeof(SessionVolumeProfile), typeof(NakedPoc), typeof(TripleBollinger),
        typeof(CompositeVolumeProfile), typeof(VwapClaire), typeof(SessionVwap), typeof(CumulativeDeltaCandles),
    };

    /// <summary>Settings the default and varied runs do not reach: overnight local windows and the longer calendar periods.</summary>
    private static readonly (string Name, Func<Indicator> Create)[] Configured =
    {
        ("SessionBackgrounds.Overnight", () => new SessionBackgrounds { FirstStart = TimeSpan.FromHours(18), FirstEnd = TimeSpan.FromHours(3) }),
        ("TimedSessionVwap.Overnight", () => new TimedSessionVwap { StartLocal = TimeSpan.FromHours(18), EndLocal = TimeSpan.FromHours(4) }),
        ("ExecutionBenchmarks.FourHours", () => new ExecutionBenchmarks { Window = ExecutionWindow.FourHours }),
        ("ExecutionBenchmarks.Month", () => new ExecutionBenchmarks { Window = ExecutionWindow.Month }),
        ("PivotPointLadders.Month", () => new PivotPointLadders { Period = PivotLadderPeriod.Month }),
        ("PivotPointLadders.Quarter", () => new PivotPointLadders { Period = PivotLadderPeriod.Quarter }),
        ("PivotPointLadders.Year", () => new PivotPointLadders { Period = PivotLadderPeriod.Year }),
    };

    private static IEnumerable<Type> Studies() => typeof(ClosedBarStudy).Assembly.GetTypes()
        .Where(t => typeof(ClosedBarStudy).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null)
        .Concat(OtherStudies).OrderBy(t => t.FullName, StringComparer.Ordinal);

    /// <summary>Bars of <paramref name="walk"/> from <paramref name="start"/>; the bars in <paramref name="synthetic"/> carry only synthetic prints.</summary>
    private static ChartModel Market(DateTime start, ChartPeriod period, SessionSettings? session, IReadOnlyList<Ohlc> walk, params int[] synthetic)
    {
        var instrument = new Instrument { Symbol = "EQUIVALENCE-FIXTURE", FeedId = "sim", TickSize = 0.25m, VolumeStep = 1 };
        IMarketDataFeed feed = session == null ? new SimulatedFeed() : new SessionFeed(session);
        var data = new InstrumentData(instrument, feed);
        for (int i = 0; i < walk.Count; i++)
            foreach (var trade in Prints(start, period, i, walk[i]))
                data.Trades.Add(synthetic.Contains(i) ? new Trade(-trade.Id, trade.Time, trade.Price, trade.Volume, trade.Side) : trade);
        return new ChartModel(data, period, new ChartSettings());
    }

    /// <summary>Every public bool option of the study flipped and every enum option moved one step (base drawing options excluded).</summary>
    private static void Vary(Indicator study)
    {
        foreach (var property in study.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.DeclaringType is not { } owner || owner == typeof(ClosedBarStudy) || owner.Assembly != typeof(ClosedBarStudy).Assembly) continue;
            if (!property.CanRead || property.GetSetMethod() == null || property.GetIndexParameters().Length > 0) continue;
            if (property.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>() is { Browsable: false }) continue;
            if (property.PropertyType == typeof(bool)) property.SetValue(study, !(bool)property.GetValue(study)!);
            else if (property.PropertyType.IsEnum)
            {
                var values = Enum.GetValues(property.PropertyType);
                int index = Array.IndexOf(values, property.GetValue(study));
                property.SetValue(study, values.GetValue((index + 1) % values.Length));
            }
        }
    }

    private static string Snapshot(Indicator study, int bars)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (study is ClosedBarStudy c)
        {
            Line($"bars {c.Bars.Count}");
            var scene = c.Scene;
            foreach (var s in scene.Boxes) Line($"box {s.From}/{s.Available}/{s.To}/{s.EndAvailable}/{s.Top}/{s.Bottom}/{s.Text}/{s.Alert}/{s.Color.ToArgb()}/{s.FillAlpha}/{s.Style}");
            foreach (var s in scene.Lines) Line($"line {s.From}/{s.Available}/{s.To}/{s.EndAvailable}/{s.Price}/{s.EndPrice}/{s.Label}/{s.Alert}/{s.Color.ToArgb()}/{s.Width}/{s.Style}");
            foreach (var m in scene.Marks) Line($"mark {m.Bar}/{m.Available}/{m.Price}/{m.Kind}/{m.Color.ToArgb()}/{m.Text}/{m.Above}");
            foreach (var t in scene.Tags) Line($"tag {t.Bar}/{t.Available}/{t.Price}/{t.Text}/{t.Back.ToArgb()}/{t.Above}");
            foreach (var (bar, color) in scene.Tints.OrderBy(t => t.Key)) Line($"tint {bar}/{color.ToArgb()}");
            foreach (var p in scene.Paths) Line($"path {p.Available}/{p.Color.ToArgb()}/{p.Width}/{p.Style}/{string.Join(";", p.Points.Select(q => FormattableString.Invariant($"{q.Bar}:{q.Price}")))}");
            Line($"dash {scene.DashTitle}");
            foreach (var row in scene.Dash) Line($"row {row.Name}/{row.Value}/{row.Color.ToArgb()}");
        }
        if (study is KeyLevels key)
            foreach (var (price, label, color) in key.LevelLabels(bars - 1)) Line($"label {price}/{label}/{color.ToArgb()}");
        foreach (var level in study.GetAlertLevels()) Line($"level {level.Id}/{level.Name}/{level.Price}/{level.FromBar}/{level.ToBar}");
        foreach (var series in study.DataSeries)
        {
            Line($"series {series.Id} {series.GetType().Name}");
            for (int bar = 0; bar < bars; bar++)
                switch (series)
                {
                    case ValueDataSeries v:
                        if (v is IValueDataSeriesAvailability a && !a.IsAvailable(bar)) Line($"{bar} -"); else Line($"{bar} {v[bar]}");
                        break;
                    case PaintbarsDataSeries p:
                        Line($"{bar} {p[bar]?.ToArgb()}");
                        break;
                    case RangeDataSeries r:
                        Line($"{bar} {r[bar]?.Upper}/{r[bar]?.Lower}");
                        break;
                }
        }
        return text.ToString();
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];

    private static Dictionary<string, string> Run()
    {
        var digests = new Dictionary<string, string>(StringComparer.Ordinal);
        var markets = new (string Name, Func<ChartModel> Create)[]
        {
            ("ny-m5", () => Market(new DateTime(2026, 3, 4, 0, 0, 0, DateTimeKind.Utc), ChartPeriod.M5, NewYorkEvening, Walk(2600, 11), 700, 1501)),
            ("utc-h1", () => Market(new DateTime(2026, 1, 26, 0, 0, 0, DateTimeKind.Utc), ChartPeriod.H1, null, Walk(1600, 5))),
        };
        foreach (var (name, create) in markets)
        {
            foreach (bool varied in new[] { false, true })
            {
                using var model = create();
                foreach (var type in Studies())
                {
                    var study = (Indicator)Activator.CreateInstance(type)!;
                    if (study is ClosedBarStudy closed) closed.MaximumObjects = 5000;
                    if (varied) Vary(study);
                    Add(model, study);
                    digests[$"{type.Name}|{name}|{(varied ? "varied" : "default")}"] = Digest(Snapshot(study, model.Series.Count));
                }
            }
            using (var model = create())
                foreach (var (configuration, make) in Configured)
                {
                    var study = make();
                    if (study is ClosedBarStudy closed) closed.MaximumObjects = 5000;
                    digests[$"{configuration}|{name}"] = Digest(Snapshot(Add(model, study), model.Series.Count));
                }
        }
        return digests;
    }

    [Fact]
    public void Processed_bars_read_from_the_chart_match_its_candles_inside_and_beyond_the_latest_kept_bars()
    {
        using var model = Market(new DateTime(2026, 3, 4, 0, 0, 0, DateTimeKind.Utc), ChartPeriod.M5, NewYorkEvening, Walk(700, 3), 300);
        var study = Add(model, new LiquiditySweeps());
        Assert.Equal(model.Series.Count - 1, study.Bars.Count); // the forming bar is not processed
        for (int i = 0; i < study.Bars.Count; i++)
        {
            var c = model.GetCandle(i);
            Assert.Equal(new StudyBar(c.Time, c.Open, c.High, c.Low, c.Close, c.Volume, c.SessionDate, c.CanCalculateCausally), study.Bars[i]);
        }
        Assert.False(study.Bars[300].Causal);
        Assert.Equal(Enumerable.Range(0, study.Bars.Count).Select(i => study.Bars[i]), study.Bars);
        Assert.Throws<ArgumentOutOfRangeException>(() => study.Bars[study.Bars.Count]);
    }

    /// <summary>
    /// The chart rebuilds its candles (a correction to a shorter or a shifted history) and marks its studies for a
    /// recalculation that runs at the next update. Until then nothing a study publishes may come from the rebuilt candles:
    /// its alert levels stay those of the bars it processed (ids built from source-bar times older than the latest kept
    /// bars included) and its bar list, which would read older bars from the chart, is empty.
    /// </summary>
    [Theory]
    [InlineData(300, 0)]
    [InlineData(900, 2)]
    public void Bars_and_alert_levels_never_read_a_rebuilt_chart_before_the_study_recalculates(int rebuiltBars, int shiftHours)
    {
        var start = new DateTime(2026, 3, 4, 0, 0, 0, DateTimeKind.Utc); var walk = Walk(900, 3);
        Func<ClosedBarStudy>[] create = { () => new MarketSessions(), () => new ProfileLevelAlerts { Period = ProfileLevelPeriod.Week } };
        using var model = Market(start, ChartPeriod.M5, NewYorkEvening, walk);
        var studies = create.Select(make => Add(model, make())).ToList();
        var processed = studies.Select(s => s.GetAlertLevels().ToList()).ToList();
        for (int k = 0; k < studies.Count; k++)
            Assert.Contains(processed[k], l => l.FromBar < studies[k].Bars.Count - 256); // an id from a bar older than the latest kept ones

        // what a feed delivering a corrected history does: the chart rebuilds and recalculates its studies at the next update
        model.Data.Trades.Replace(Enumerable.Range(0, rebuiltBars).SelectMany(i => Prints(start.AddHours(shiftHours), ChartPeriod.M5, i, walk[i])));
        var appended = (Action<int, int>)typeof(InstrumentData).GetField(nameof(InstrumentData.TradesAppended), BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model.Data)!;
        appended(0, model.Data.Trades.Count);
        Assert.Equal(rebuiltBars, model.Series.Count);

        for (int k = 0; k < studies.Count; k++)
        {
            Assert.Equal(processed[k], studies[k].GetAlertLevels());
            Assert.Empty(studies[k].Bars);
        }
        Render(model);

        model.Update();
        for (int k = 0; k < studies.Count; k++)
        {
            Assert.Equal(rebuiltBars - 1, studies[k].Bars.Count);
            Assert.Equal(Add(model, create[k]()).GetAlertLevels(), studies[k].GetAlertLevels());
        }
    }

    [Fact]
    public void Studies_publish_exactly_what_they_published_before_the_shared_candle_access()
    {
        var actual = Run();
        Assert.Equal(Expected.Keys.Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        var changed = actual.Where(x => Expected[x.Key] != x.Value).Select(x => $"{x.Key} = {x.Value}").ToList();
        Assert.True(changed.Count == 0, "Changed output: " + string.Join(", ", changed));
    }

    private static readonly Dictionary<string, string> Expected = new(StringComparer.Ordinal)
    {
        ["AnchoredMarketStructure|ny-m5|default"] = "15F0470C62CD5B45948D2393",
        ["AnchoredMarketStructure|ny-m5|varied"] = "15F0470C62CD5B45948D2393",
        ["AnchoredMarketStructure|utc-h1|default"] = "4E8945DFFE2F0015D4D27445",
        ["AnchoredMarketStructure|utc-h1|varied"] = "4E8945DFFE2F0015D4D27445",
        ["AsianSessionSweeps|ny-m5|default"] = "934472A1B688B53097E61EFC",
        ["AsianSessionSweeps|ny-m5|varied"] = "62E4A3BEE4652FF67E3FEC68",
        ["AsianSessionSweeps|utc-h1|default"] = "03123BDB8289B71D503E20EF",
        ["AsianSessionSweeps|utc-h1|varied"] = "1BADA4B9724D5B367868C36F",
        ["BreakoutTestsRetests|ny-m5|default"] = "7D24AAA7304DF080FB96B4A3",
        ["BreakoutTestsRetests|ny-m5|varied"] = "8F98E1091E5BD8BAE253F003",
        ["BreakoutTestsRetests|utc-h1|default"] = "D701D52823B50BB62E89A733",
        ["BreakoutTestsRetests|utc-h1|varied"] = "C94BA1DEA2E912EF8EA8AA4C",
        ["CompositeVolumeProfile|ny-m5|default"] = "DDECF02DBEE7B7BA7E0CCAB6",
        ["CompositeVolumeProfile|ny-m5|varied"] = "8A531CECD949772CB8EA9FEC",
        ["CompositeVolumeProfile|utc-h1|default"] = "5B43BB83136A647F31CA900A",
        ["CompositeVolumeProfile|utc-h1|varied"] = "285200472BC719F578F4A066",
        ["CumulativeDeltaCandles|ny-m5|default"] = "BB8DA171C75A583A07050CF8",
        ["CumulativeDeltaCandles|ny-m5|varied"] = "BEAD0D1FE4FC5F3965D7ACD8",
        ["CumulativeDeltaCandles|utc-h1|default"] = "B340DA145468D299235C633B",
        ["CumulativeDeltaCandles|utc-h1|varied"] = "B340DA145468D299235C633B",
        ["DoubleInsideDay|ny-m5|default"] = "6DBB1C859812875B15CA703C",
        ["DoubleInsideDay|ny-m5|varied"] = "712B64BBB1AD8397C36F10CF",
        ["DoubleInsideDay|utc-h1|default"] = "51788C1737A4C5B5155E3BAD",
        ["DoubleInsideDay|utc-h1|varied"] = "7F8F3AE1CB25BC4B0286179B",
        ["EqualHighsLowsFvg|ny-m5|default"] = "875B2F48AF8F436A1BC6A1CC",
        ["EqualHighsLowsFvg|ny-m5|varied"] = "875B2F48AF8F436A1BC6A1CC",
        ["EqualHighsLowsFvg|utc-h1|default"] = "937D94FCA20F8B8C21A43A16",
        ["EqualHighsLowsFvg|utc-h1|varied"] = "937D94FCA20F8B8C21A43A16",
        ["ExecutionBenchmarks.FourHours|ny-m5"] = "62C54E5A990424E5B3475891",
        ["ExecutionBenchmarks.FourHours|utc-h1"] = "35D5FD4378DA267F8E29F796",
        ["ExecutionBenchmarks.Month|ny-m5"] = "75D6E8FC47845478931F709E",
        ["ExecutionBenchmarks.Month|utc-h1"] = "E774117A55F1D82E5C0D0E5B",
        ["ExecutionBenchmarks|ny-m5|default"] = "3597D07F6F8A94C668D4F88F",
        ["ExecutionBenchmarks|ny-m5|varied"] = "9943200E0DCED222F092A5F7",
        ["ExecutionBenchmarks|utc-h1|default"] = "C4D1BCD6F3DC969354DE7471",
        ["ExecutionBenchmarks|utc-h1|varied"] = "0CDF6CD36CACF5E62A7DE383",
        ["GapFillBreakouts|ny-m5|default"] = "FADB80400F64533E2A30E832",
        ["GapFillBreakouts|ny-m5|varied"] = "FADB80400F64533E2A30E832",
        ["GapFillBreakouts|utc-h1|default"] = "43022F5584FF8D2C18099658",
        ["GapFillBreakouts|utc-h1|varied"] = "43022F5584FF8D2C18099658",
        ["HtfStructure|ny-m5|default"] = "9B8E414B282F0633F56D74BD",
        ["HtfStructure|ny-m5|varied"] = "8BDF819EB03ED7E4A4A392CC",
        ["HtfStructure|utc-h1|default"] = "175350A5D38EAEF91F7FD874",
        ["HtfStructure|utc-h1|varied"] = "BE9321BCDF15497948047FC0",
        ["KeyLevels|ny-m5|default"] = "E63AA3E65A64F3D65758744B",
        ["KeyLevels|ny-m5|varied"] = "EC0DD05ABBE8D879058259B9",
        ["KeyLevels|utc-h1|default"] = "4019BA97F7A0C4F58F4D884F",
        ["KeyLevels|utc-h1|varied"] = "2958ECAA0EBB30B454DFA154",
        ["LineBreak|ny-m5|default"] = "559C16BF49FEEA240ABB6BAE",
        ["LineBreak|ny-m5|varied"] = "E1239223E3185D0375D349FE",
        ["LineBreak|utc-h1|default"] = "D836DB011685642A01E0ADF1",
        ["LineBreak|utc-h1|varied"] = "1E75316B3C5DE1C1344F485D",
        ["LiquiditySweeps|ny-m5|default"] = "F8D928694F48CCA7D02DA09D",
        ["LiquiditySweeps|ny-m5|varied"] = "7375D323CE4475F3798EDCEC",
        ["LiquiditySweeps|utc-h1|default"] = "9599717E71D52424DA9BFB64",
        ["LiquiditySweeps|utc-h1|varied"] = "16D6D6268CC6CB48FC177758",
        ["MarketSessions|ny-m5|default"] = "21506C5206D06A2DDE9883BA",
        ["MarketSessions|ny-m5|varied"] = "3833E37851767D023278EBDB",
        ["MarketSessions|utc-h1|default"] = "37A39982ACEE6C7B4B386EAE",
        ["MarketSessions|utc-h1|varied"] = "269D8BD52B9391D5E7EB685B",
        ["MultiPeriodVwap|ny-m5|default"] = "12FD758D19848B5E8550AA6E",
        ["MultiPeriodVwap|ny-m5|varied"] = "1D9CBE238A0FC6FF87DDDC01",
        ["MultiPeriodVwap|utc-h1|default"] = "C8B3427C6EA7DDDB9D068124",
        ["MultiPeriodVwap|utc-h1|varied"] = "F79B9B937DBB48E6F8A3CB71",
        ["NakedPoc|ny-m5|default"] = "FB9D28250C568F7F118E5379",
        ["NakedPoc|ny-m5|varied"] = "6538038511E0D49E83EF4017",
        ["NakedPoc|utc-h1|default"] = "0D7E96152D67BA9E4A6B4B1E",
        ["NakedPoc|utc-h1|varied"] = "1C9C75C12EF1B0D946F81201",
        ["PivotPointLadders.Month|ny-m5"] = "F795A12EED824C77454B96A3",
        ["PivotPointLadders.Month|utc-h1"] = "2D90BB55B0B23E8890F68574",
        ["PivotPointLadders.Quarter|ny-m5"] = "F795A12EED824C77454B96A3",
        ["PivotPointLadders.Quarter|utc-h1"] = "273559030607307B3B90B550",
        ["PivotPointLadders.Year|ny-m5"] = "F795A12EED824C77454B96A3",
        ["PivotPointLadders.Year|utc-h1"] = "273559030607307B3B90B550",
        ["PivotPointLadders|ny-m5|default"] = "96560A18722B1747287A24B9",
        ["PivotPointLadders|ny-m5|varied"] = "CB97CDB4A551053F17A9FAF8",
        ["PivotPointLadders|utc-h1|default"] = "5E65F03724DE0F0159053F9D",
        ["PivotPointLadders|utc-h1|varied"] = "C1A33CBED62BBDF70C41CC40",
        ["PriorClosingVwap|ny-m5|default"] = "5DE6C4999464F78624A0C20D",
        ["PriorClosingVwap|ny-m5|varied"] = "C4350A5FB5C32C3CD98FF67E",
        ["PriorClosingVwap|utc-h1|default"] = "0E9863B5344CFC12965D7FA8",
        ["PriorClosingVwap|utc-h1|varied"] = "5A83CCB6ABC1FD546F763DF3",
        ["PriorDayFvg|ny-m5|default"] = "AD74DEB4F38A3A1A5C7A51C7",
        ["PriorDayFvg|ny-m5|varied"] = "ED56D978444B1C6D45235E15",
        ["PriorDayFvg|utc-h1|default"] = "B00C05280F3E4BD5DC537E94",
        ["PriorDayFvg|utc-h1|varied"] = "DC1624FC2B698DFB2552A4B6",
        ["ProfileLevelAlerts|ny-m5|default"] = "AB4193960D99BAF4B857ECDA",
        ["ProfileLevelAlerts|ny-m5|varied"] = "2FC0ECF5486C4A64610F879E",
        ["ProfileLevelAlerts|utc-h1|default"] = "FE7D4858313DA9BCB27BA901",
        ["ProfileLevelAlerts|utc-h1|varied"] = "A5FD492B3FBCA3AD19152BCB",
        ["ProfileTails|ny-m5|default"] = "1ABBBBF9D565554B3092F7F4",
        ["ProfileTails|ny-m5|varied"] = "1ABBBBF9D565554B3092F7F4",
        ["ProfileTails|utc-h1|default"] = "5BBD97106C8308DD3A2C08AB",
        ["ProfileTails|utc-h1|varied"] = "5BBD97106C8308DD3A2C08AB",
        ["RollingVwap|ny-m5|default"] = "0DFBACFEC8D815AB81E26445",
        ["RollingVwap|ny-m5|varied"] = "14DC32D2C3DB976DFB5ED1D5",
        ["RollingVwap|utc-h1|default"] = "DA7E5A7B5E5A31D60D7CDF67",
        ["RollingVwap|utc-h1|varied"] = "B40CB4A99EB6C9EF2C6A5500",
        ["SessionBackgrounds.Overnight|ny-m5"] = "3106B59C5F337697F8FAA164",
        ["SessionBackgrounds.Overnight|utc-h1"] = "F56DB31B8680056DD39471DE",
        ["SessionBackgrounds|ny-m5|default"] = "86DC31CFDA973F8E383DE833",
        ["SessionBackgrounds|ny-m5|varied"] = "D1EE34070AD970423030C617",
        ["SessionBackgrounds|utc-h1|default"] = "4D1AC86C9DBCDABC3D33BA8E",
        ["SessionBackgrounds|utc-h1|varied"] = "6FEDA43EFD049DF47A881C36",
        ["SessionGapFill|ny-m5|default"] = "D6A1795A952FD0F555CE34DA",
        ["SessionGapFill|ny-m5|varied"] = "D6A1795A952FD0F555CE34DA",
        ["SessionGapFill|utc-h1|default"] = "82830E86655E722239E7B43D",
        ["SessionGapFill|utc-h1|varied"] = "82830E86655E722239E7B43D",
        ["SessionMap|ny-m5|default"] = "AA19DE3B35D1BF781F11655B",
        ["SessionMap|ny-m5|varied"] = "F792132365348DD52874435F",
        ["SessionMap|utc-h1|default"] = "7BFC7152887645DEF9E294E5",
        ["SessionMap|utc-h1|varied"] = "A8C20AF23AFB94C1658A763E",
        ["SessionSweepInverseFvg|ny-m5|default"] = "785F10B7F5B049538111B12F",
        ["SessionSweepInverseFvg|ny-m5|varied"] = "FE4CBB4164FC124BD5C0192C",
        ["SessionSweepInverseFvg|utc-h1|default"] = "E9A5481365BE42FF24EBDAF7",
        ["SessionSweepInverseFvg|utc-h1|varied"] = "16BCA18DE67842269416A33B",
        ["SessionSweeps|ny-m5|default"] = "7A722DBF5ED4E1658ECB51E7",
        ["SessionSweeps|ny-m5|varied"] = "2F061F0486402C7E26D6E97C",
        ["SessionSweeps|utc-h1|default"] = "3A52E233AE5D4B3AAADFC731",
        ["SessionSweeps|utc-h1|varied"] = "FBEE7939F4704D6F3BDCB928",
        ["SessionVolumeProfile|ny-m5|default"] = "29BF4DD2B2CA38059FFA089B",
        ["SessionVolumeProfile|ny-m5|varied"] = "DB3B85EDDF8B75EC5EA9D22A",
        ["SessionVolumeProfile|utc-h1|default"] = "7FF4446041354373587E653D",
        ["SessionVolumeProfile|utc-h1|varied"] = "F14B6C3770C75908B5125B27",
        ["SessionVwap|ny-m5|default"] = "1C04FAE3018672297BB00804",
        ["SessionVwap|ny-m5|varied"] = "E14D238551B6F54DC8331D44",
        ["SessionVwap|utc-h1|default"] = "94338EEED855FCD571AD6BEB",
        ["SessionVwap|utc-h1|varied"] = "98D0A134E8F7C263094B256E",
        ["SlidingVolumeProfile|ny-m5|default"] = "528445362AD087254E62C11C",
        ["SlidingVolumeProfile|ny-m5|varied"] = "87C93C1E7F2240B00BBC9FC5",
        ["SlidingVolumeProfile|utc-h1|default"] = "C651A715FD79728366E4BD54",
        ["SlidingVolumeProfile|utc-h1|varied"] = "C651A715FD79728366E4BD54",
        ["StructureRegimeOscillator|ny-m5|default"] = "D62732456A331C113C03D04B",
        ["StructureRegimeOscillator|ny-m5|varied"] = "D62732456A331C113C03D04B",
        ["StructureRegimeOscillator|utc-h1|default"] = "8D25B857DD146FA4C38CC890",
        ["StructureRegimeOscillator|utc-h1|varied"] = "8D25B857DD146FA4C38CC890",
        ["StructureScatterPanel|ny-m5|default"] = "B6D27C289A275F0C83D43C11",
        ["StructureScatterPanel|ny-m5|varied"] = "39B2A421AC8C951696429C5B",
        ["StructureScatterPanel|utc-h1|default"] = "438EF343C35C8A2CEA32D85B",
        ["StructureScatterPanel|utc-h1|varied"] = "75431565AF12E7FDCC6DF8B2",
        ["StructureShiftSweeps|ny-m5|default"] = "BFDCB2718F2FAC217301F371",
        ["StructureShiftSweeps|ny-m5|varied"] = "F21C28E80599822E00BE4C97",
        ["StructureShiftSweeps|utc-h1|default"] = "2704F17D5021B6A383A469C3",
        ["StructureShiftSweeps|utc-h1|varied"] = "F9D70C3F7AE4629430336C63",
        ["StructureTrendPanel|ny-m5|default"] = "FD3B4B49B022E7F937F4B59C",
        ["StructureTrendPanel|ny-m5|varied"] = "FD3B4B49B022E7F937F4B59C",
        ["StructureTrendPanel|utc-h1|default"] = "84DDDDCFD2DC336642ED95D6",
        ["StructureTrendPanel|utc-h1|varied"] = "84DDDDCFD2DC336642ED95D6",
        ["SupplyDemandZones|ny-m5|default"] = "F961081ED127F2F758AD3BB2",
        ["SupplyDemandZones|ny-m5|varied"] = "F961081ED127F2F758AD3BB2",
        ["SupplyDemandZones|utc-h1|default"] = "28C905138AC76A749E62799B",
        ["SupplyDemandZones|utc-h1|varied"] = "28C905138AC76A749E62799B",
        ["TimedSessionVwap.Overnight|ny-m5"] = "B8B1D991433F0CB3DF9854FE",
        ["TimedSessionVwap.Overnight|utc-h1"] = "0D65B9D8C0D889C3B6B29888",
        ["TimedSessionVwap|ny-m5|default"] = "2F5A819344376A51F075937F",
        ["TimedSessionVwap|ny-m5|varied"] = "A9D9994582F8625971F4FCA4",
        ["TimedSessionVwap|utc-h1|default"] = "0E5BA243A0DF3990C482A525",
        ["TimedSessionVwap|utc-h1|varied"] = "599572B839A0DF7D7227BE88",
        ["TripleBollinger|ny-m5|default"] = "E1B3D7A78410C4018FED97CC",
        ["TripleBollinger|ny-m5|varied"] = "CE951A1E2616B90F344CBC9A",
        ["TripleBollinger|utc-h1|default"] = "85FEFF7315E914E8859CE8C4",
        ["TripleBollinger|utc-h1|varied"] = "4DB730FE00735B42B83D232F",
        ["ValueAreaReversion|ny-m5|default"] = "876E125C44B0A4531B207B3B",
        ["ValueAreaReversion|ny-m5|varied"] = "91227BFF23DFD65F5321BCB0",
        ["ValueAreaReversion|utc-h1|default"] = "502D1310D2A6105FC9FF89A2",
        ["ValueAreaReversion|utc-h1|varied"] = "2DE0123502D7EBC4C422074A",
        ["VolumeHeatHours|ny-m5|default"] = "2CB15731621540ADE55BE623",
        ["VolumeHeatHours|ny-m5|varied"] = "2CB15731621540ADE55BE623",
        ["VolumeHeatHours|utc-h1|default"] = "540AB7EDAE9F6EBA132249E1",
        ["VolumeHeatHours|utc-h1|varied"] = "540AB7EDAE9F6EBA132249E1",
        ["VolumeProfileValueArea|ny-m5|default"] = "FBC08C9EB19C4B809C2FD0F3",
        ["VolumeProfileValueArea|ny-m5|varied"] = "35C6CB1BFDED97686D2500FE",
        ["VolumeProfileValueArea|utc-h1|default"] = "A855D770E40D26D288E0620D",
        ["VolumeProfileValueArea|utc-h1|varied"] = "A855D770E40D26D288E0620D",
        ["VwapClaire|ny-m5|default"] = "3AEFAF2F0955E771794C2B6A",
        ["VwapClaire|ny-m5|varied"] = "EC584369B4DE9755EE082638",
        ["VwapClaire|utc-h1|default"] = "E78573EDD08EC01BB0CB4506",
        ["VwapClaire|utc-h1|varied"] = "1C3973091A56C586590E3941",
        ["VwapSuite|ny-m5|default"] = "B80272E82792808963565D67",
        ["VwapSuite|ny-m5|varied"] = "DF4F53D374DA90CCD38A53EA",
        ["VwapSuite|utc-h1|default"] = "E15C683241F9A28F232D8FB0",
        ["VwapSuite|utc-h1|varied"] = "F7C75B6BF7F732EA4EBBEEF6",
        ["WaveExtensions|ny-m5|default"] = "F0813740871E777A6E532468",
        ["WaveExtensions|ny-m5|varied"] = "F0813740871E777A6E532468",
        ["WaveExtensions|utc-h1|default"] = "E0A73C174D43823942DE9211",
        ["WaveExtensions|utc-h1|varied"] = "C47ACEE9151759AF0A55875E",
    };
}
