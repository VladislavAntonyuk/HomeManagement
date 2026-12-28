using System.Globalization;
using HomeManagement.Application.DeviceManagement;
using HomeManagement.Components.Dialogs;
using HomeManagement.Infrastructure.Database.Entities;
using HomeManagement.Shared;
using HomeManagement.Shared.Api;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using MudBlazor.Charts;

namespace HomeManagement.Components.Pages;

/// <summary>
/// The charts of the readings the user chose, of any device. The period is in the address, so a reload or a paused tab keeps it.
/// </summary>
public partial class History(
    HistoryService history,
    HistoryChartService chartService,
    DeviceStateStore stateStore,
    NavigationManager navigation,
    IDialogService dialogService,
    ISnackbar snackbar) : LiveComponentBase, IDisposable
{
    private static readonly DialogOptions EditorOptions = new()
    {
        BackdropClick = false,
        FullWidth = true,
        MaxWidth = MaxWidth.Small,
        Position = DialogPosition.Center
    };

    // Told apart by people with color blindness, and clear on both the light and the dark theme.
    private const string AverageColor = "#338ced";
    private const string HighestColor = "#e76624";
    private const string LowestColor = "#00a888";

    // Sortable and the same in every language, so it can be read back.
    private const string TooltipTimeFormat = "s";

    private readonly HashSet<int> _tables = [];
    private IReadOnlyList<string> _keepers = [];
    private List<HistoryChart>? _chosen;
    private HistoryPeriod _period = HistoryPeriod.Day;
    private DeviceTelemetry? _telemetry;
    private HistorySnapshot? _snapshot;
    private List<DeviceCharts> _groups = [];

    [SupplyParameterFromQuery(Name = "period")]
    public string? PeriodQuery { get; set; }

    protected override async Task OnInitializedAsync()
    {
        stateStore.TelemetryChanged += OnTelemetryChanged;
        stateStore.DevicesChanged += OnChartsChanged;
        chartService.ChartsChanged += OnChartsChanged;
        await LoadAsync();
    }

    protected override void OnParametersSet()
    {
        _period = HistoryPeriod.All.FirstOrDefault(x => PeriodSlug(x) == PeriodQuery) ?? HistoryPeriod.Day;
        Refresh();
    }

    private async Task LoadAsync()
    {
        var chosen = await chartService.ListAsync();
        _keepers = await history.GetKeepersAsync();
        _chosen = chosen;
    }

    /// <summary>
    /// Shows the latest history the hub has.
    /// </summary>
    private void Refresh()
    {
        var latest = history.GetLatest(_keepers, _period);
        if (!ReferenceEquals(latest, _telemetry))
        {
            _telemetry = latest;
            _snapshot = latest is null ? null : history.Parse(latest);
        }

        var readings = (_snapshot?.Readings ?? []).ToLookup(x => (x.DeviceId, x.Reading));
        _groups =
        [
            .. (_chosen ?? [])
                .GroupBy(x => x.DeviceId)
                .Select(x => new DeviceCharts(x.First().Device, [.. x.Select(ToCard)]))
                .OrderBy(x => x.Device.Name, StringComparer.CurrentCultureIgnoreCase)
        ];

        ChartCard ToCard(HistoryChart chosen) => new(
            chosen,
            DisplayFormatter.FormatReadingName(chosen.Name),
            readings[(chosen.Device.DeviceId, chosen.Reading)].FirstOrDefault() is { } reading ? ToChart(reading, _period, _snapshot!) : null);
    }

    private async Task AddAsync()
    {
        var options = await chartService.GetOptionsAsync();
        if (options.Count == 0)
        {
            snackbar.Add(_snapshot is null ? Strings.History_EmptyHint : Strings.History_AllAdded, Severity.Info);
            return;
        }

        var dialog = await dialogService.ShowAsync<HistoryChartAddDialog>(
            Strings.History_Add,
            new DialogParameters<HistoryChartAddDialog> { { x => x.Options, options } },
            EditorOptions);
        if (await dialog.Result is { Canceled: false, Data: IReadOnlyCollection<HistoryChartOption> chosen })
        {
            snackbar.Add(await chartService.AddAsync(chosen));
        }
    }

    private async Task DeleteAsync(ChartCard card)
    {
        if (await dialogService.ConfirmAsync(Strings.History_RemoveTitle, string.Format(Strings.History_RemoveConfirm, card.Title, card.Chosen.Device.Name), Strings.Common_Remove))
        {
            snackbar.Add(await chartService.DeleteAsync(card.Chosen.Id), Severity.Warning);
        }
    }

    private async Task MoveAsync(ChartCard card, int offset)
    {
        var result = await chartService.MoveAsync(card.Chosen.Id, offset);
        if (!result.IsSuccess)
        {
            snackbar.Add(result);
        }
    }

    private void SetPeriod(HistoryPeriod period)
        => navigation.NavigateTo(navigation.GetUriWithQueryParameter("period", PeriodSlug(period)), replace: true);

    private void ToggleTable(int id)
    {
        if (!_tables.Remove(id))
        {
            _tables.Add(id);
        }
    }

    private string Summary()
        => _snapshot is null ? Strings.History_Subtitle : string.Format(Strings.History_Updated, _snapshot.ToUtc.ToLocalTime().ToString("g"));

    /// <summary>
    /// The value in the address, or null for the day, which is the default.
    /// </summary>
    private static string? PeriodSlug(HistoryPeriod period) => period == HistoryPeriod.Day ? null : period.Key[(period.Key.LastIndexOf('/') + 1)..];

    private static string PeriodName(HistoryPeriod period)
        => period == HistoryPeriod.Day ? Strings.History_Day
            : period == HistoryPeriod.Week ? Strings.History_Week
            : period == HistoryPeriod.Month ? Strings.History_Month
            : Strings.History_HalfYear;

    private static string FormatTime(DateTimeOffset utc) => utc.ToLocalTime().ToString("g");

    /// <summary>
    /// What a point covers, e.g. "28 Dec" and "12:00 - 13:00"; no time when it covers a whole day.
    /// </summary>
    private (string Day, string? Time) FormatPoint(DateTime localStart)
    {
        var day = localStart.ToString("d MMM");
        if (_period.Resolution >= TimeSpan.FromDays(1))
        {
            return (day, null);
        }

        // The last point is not over yet.
        var end = _period.GetPointEnd(localStart);
        if (_snapshot is not null && end > _snapshot.ToUtc.LocalDateTime)
        {
            end = _snapshot.ToUtc.LocalDateTime;
        }

        return (day, $"{localStart:t} - {end:t}");
    }

    private static DateTime ParseTooltipTime(string localStart)
        => DateTime.ParseExact(localStart, TooltipTimeFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// Keeps the tooltip inside the chart, also on a phone, where it takes half of the width.
    /// </summary>
    private ChartTooltipAnchorPositionX GetTooltipAnchor(DateTime localStart)
    {
        var position = _snapshot is null ? 0.5 : (localStart - _snapshot.FromUtc.LocalDateTime) / (_snapshot.ToUtc - _snapshot.FromUtc);
        return position switch
        {
            < 0.3 => ChartTooltipAnchorPositionX.Start,
            > 0.7 => ChartTooltipAnchorPositionX.End,
            _ => ChartTooltipAnchorPositionX.Center
        };
    }

    private static string SeriesName(string color) => color switch
    {
        HighestColor => Strings.History_Highest,
        LowestColor => Strings.History_Lowest,
        _ => Strings.History_Average
    };

    private string PointNote()
        => _period == HistoryPeriod.Day ? Strings.History_PointHour
            : _period == HistoryPeriod.Week ? Strings.History_PointTwoHours
            : _period == HistoryPeriod.Month ? Strings.History_PointEightHours
            : Strings.History_PointDay;

    /// <summary>
    /// Whole seconds, e.g. "timeRemainingSeconds", are shown in hours.
    /// </summary>
    private static ReadingChart ToChart(HistoryReading reading, HistoryPeriod period, HistorySnapshot snapshot)
    {
        var isDuration = DisplayFormatter.IsSecondsReading(reading.Name);
        var scale = isDuration ? 1 / 3600d : 1;
        var unit = isDuration ? Strings.History_Hours : reading.Unit;
        var points = isDuration
            ? [.. reading.Points.Select(x => x with { Average = x.Average * scale, Min = x.Min * scale, Max = x.Max * scale })]
            : reading.Points;
        return new ReadingChart(
            unit,
            reading.Average * scale,
            reading.Min * scale,
            reading.MinAtUtc,
            reading.Max * scale,
            reading.MaxAtUtc,
            points,
            [
                ToSeries(Strings.History_Highest, points, x => x.Max, snapshot, period.Resolution),
                ToSeries(Strings.History_Average, points, x => x.Average, snapshot, period.Resolution),
                ToSeries(Strings.History_Lowest, points, x => x.Min, snapshot, period.Resolution)
            ],
            ToOptions(period));
    }

    /// <summary>
    /// A line of the chart, with a gap where the device sent nothing, e.g. because it was offline.
    /// It covers the whole period, so all charts have the same time axis, also when a device is new.
    /// </summary>
    private static ChartSeries<double> ToSeries(string name, IReadOnlyList<HistoryPoint> points, Func<HistoryPoint, double> value, HistorySnapshot snapshot, TimeSpan resolution)
    {
        List<ChartPoint<double>> chartPoints = [];
        if (points.Count > 0 && points[0].StartUtc > snapshot.FromUtc)
        {
            AddEmpty(snapshot.FromUtc, points[0]);
        }

        HistoryPoint? previous = null;
        foreach (var point in points)
        {
            // A period is up to an hour longer when the clocks change.
            if (previous is not null && point.StartUtc - previous.StartUtc > resolution * 1.5)
            {
                AddEmpty(previous.StartUtc + resolution, previous);
            }

            chartPoints.Add(new ChartPoint<double>(point.StartUtc.LocalDateTime, value(point)));
            previous = point;
        }

        if (previous is not null && previous.StartUtc < snapshot.ToUtc)
        {
            AddEmpty(snapshot.ToUtc, previous);
        }

        return new ChartSeries<double> { Name = name, Data = new ChartData<double>(chartPoints) };

        // The chart still counts the value of an empty point when it scales the axis, so it takes the one of a neighbor.
        void AddEmpty(DateTimeOffset time, HistoryPoint neighbor)
            => chartPoints.Add(new ChartPoint<double>(time.LocalDateTime, value(neighbor)) { HasValue = false });
    }

    private static TimeSeriesChartOptions ToOptions(HistoryPeriod period)
    {
        // The labels are on full hours, and a short one fits on a phone.
        var isTwelveHourClock = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('h');
        // The last day starts yesterday, so without the day of the week its times look out of order.
        var (labelSpacing, labelFormat) = period.Range.TotalDays switch
        {
            <= 1 => (TimeSpan.FromHours(8), isTwelveHourClock ? "ddd h tt" : "ddd HH:mm"),
            <= 7 => (TimeSpan.FromDays(1), "ddd"),
            <= 31 => (TimeSpan.FromDays(7), "d MMM"),
            _ => (TimeSpan.FromDays(60), "d MMM")
        };
        return new TimeSeriesChartOptions
        {
            ChartPalette = [HighestColor, AverageColor, LowestColor],
            // One legend above the charts is enough for all of them.
            ShowLegend = false,
            LineStrokeWidth = 2,
            MaxNumYAxisTicks = 6,
            YAxisToStringFunc = FormatNumber,
            TimeLabelSpacing = labelSpacing,
            TimeLabelSpacingRounding = true,
            TimeLabelFormat = labelFormat,
            // The tooltip of the page turns it into the time the point covers.
            TooltipTimeLabelFormat = TooltipTimeFormat,
            ShowToolTipsOnTouch = true
        };
    }

    private static string FormatNumber(double value) => value.ToString("#,0.##");

    private void OnTelemetryChanged() => UpdateLive(() =>
    {
        // Every device reports all the time; only a new history changes the page.
        if (_chosen is not null && !ReferenceEquals(history.GetLatest(_keepers, _period), _telemetry))
        {
            Refresh();
            StateHasChanged();
        }

        return Task.CompletedTask;
    });

    private void OnChartsChanged() => UpdateLive(async () =>
    {
        await LoadAsync();
        Refresh();
        StateHasChanged();
    });

    public void Dispose()
    {
        stateStore.TelemetryChanged -= OnTelemetryChanged;
        stateStore.DevicesChanged -= OnChartsChanged;
        chartService.ChartsChanged -= OnChartsChanged;
    }

    private sealed record DeviceCharts(Device Device, IReadOnlyList<ChartCard> Cards);

    /// <param name="Chart">Null when the device reported nothing in the period.</param>
    private sealed record ChartCard(HistoryChart Chosen, string Title, ReadingChart? Chart);

    private sealed record ReadingChart(
        string? Unit,
        double Average,
        double Min,
        DateTimeOffset MinAtUtc,
        double Max,
        DateTimeOffset MaxAtUtc,
        IReadOnlyList<HistoryPoint> Points,
        List<ChartSeries<double>> Series,
        TimeSeriesChartOptions Options)
    {
        public string Format(double value) => $"{FormatNumber(value)}{(Unit is null ? null : $" {Unit}")}";
    }
}
