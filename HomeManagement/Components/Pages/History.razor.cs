using HomeManagement.Application.DeviceManagement;
using HomeManagement.Shared;
using HomeManagement.Shared.Api;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace HomeManagement.Components.Pages;

/// <summary>
/// Charts of the numeric readings of a device. The device and the period are in the address, so a reload or a paused tab keeps them.
/// </summary>
public partial class History(HistoryService history, DeviceService deviceService, DeviceStateStore stateStore, NavigationManager navigation) : LiveComponentBase, IDisposable
{
    private const string SecondsSuffix = "Seconds";

    // Told apart by people with color blindness, and clear on both the light and the dark theme.
    private const string AverageColor = "#338ced";
    private const string HighestColor = "#e76624";
    private const string LowestColor = "#00a888";

    private readonly HashSet<string> _tables = [];
    private IReadOnlyList<string>? _keepers;
    private Dictionary<string, string> _names = [];
    private List<(string Id, string Name)> _devices = [];
    private HistoryPeriod _period = HistoryPeriod.Day;
    private string? _deviceId;
    private DeviceTelemetry? _telemetry;
    private HistorySnapshot? _snapshot;
    private List<ReadingChart> _charts = [];

    [SupplyParameterFromQuery(Name = "device")]
    public string? DeviceQuery { get; set; }

    [SupplyParameterFromQuery(Name = "period")]
    public string? PeriodQuery { get; set; }

    protected override async Task OnInitializedAsync()
    {
        stateStore.TelemetryChanged += OnTelemetryChanged;
        stateStore.DevicesChanged += OnDevicesChanged;
        await LoadDevicesAsync();
    }

    protected override void OnParametersSet()
    {
        _period = HistoryPeriod.All.FirstOrDefault(x => PeriodSlug(x) == PeriodQuery) ?? HistoryPeriod.Day;
        Refresh();
    }

    private async Task LoadDevicesAsync()
    {
        var names = (await deviceService.ListAsync(new SearchRequest())).ToDictionary(x => x.DeviceId, x => x.Name);
        var keepers = await history.GetKeepersAsync();
        _names = names;
        _keepers = keepers;
        _telemetry = null;
    }

    /// <summary>
    /// Shows the latest history the hub has; the same one is not read again.
    /// </summary>
    /// <returns>Whether the page changed.</returns>
    private bool Refresh()
    {
        if (_keepers is null)
        {
            return false;
        }

        var latest = history.GetLatest(_keepers, _period);
        var isNew = latest is null || !ReferenceEquals(latest, _telemetry);
        if (isNew)
        {
            _telemetry = latest;
            _snapshot = latest is null ? null : history.Parse(latest);

            // The history of a deleted device stays until it is too old, but the hub does not show the device any more.
            _devices = [.. (_snapshot?.Readings ?? [])
                .Select(x => x.DeviceId)
                .Distinct()
                .Where(_names.ContainsKey)
                .Select(x => (x, _names[x]))
                .OrderBy(x => x.Item2, StringComparer.CurrentCultureIgnoreCase)];
        }

        var deviceId = _devices.Any(x => x.Id == DeviceQuery) ? DeviceQuery : _devices.Select(x => x.Id).FirstOrDefault();
        if (!isNew && deviceId == _deviceId)
        {
            return false;
        }

        _deviceId = deviceId;
        _charts = _snapshot is null ? [] : [.. _snapshot.Readings.Where(x => x.DeviceId == deviceId).Select(x => ToChart(x, _period, _snapshot))];
        return true;
    }

    private void SetPeriod(HistoryPeriod period) => Navigate("period", PeriodSlug(period));

    private void SetDevice(string? deviceId) => Navigate("device", deviceId);

    private void Navigate(string parameter, string? value)
        => navigation.NavigateTo(navigation.GetUriWithQueryParameter(parameter, value), replace: true);

    private void ToggleTable(string key)
    {
        if (!_tables.Remove(key))
        {
            _tables.Add(key);
        }
    }

    private string? DeviceName(string? deviceId) => deviceId is null ? null : _names.GetValueOrDefault(deviceId, deviceId);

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

    private string FormatPeriodStart(DateTimeOffset utc) => utc.ToLocalTime().ToString(_period.Resolution < TimeSpan.FromDays(1) ? "g" : "d");

    /// <summary>
    /// Names a reading for people, e.g. "solar1.power" as "Solar1 · Power". Whole seconds, e.g. "timeRemainingSeconds", are shown in hours.
    /// </summary>
    private static ReadingChart ToChart(HistoryReading reading, HistoryPeriod period, HistorySnapshot snapshot)
    {
        var isDuration = reading.Name.EndsWith(SecondsSuffix, StringComparison.Ordinal) && reading.Name.Length > SecondsSuffix.Length;
        var name = isDuration ? reading.Name[..^SecondsSuffix.Length] : reading.Name;
        var scale = isDuration ? 1 / 3600d : 1;
        var unit = isDuration ? Strings.History_Hours : reading.Unit;
        var points = isDuration
            ? [.. reading.Points.Select(x => x with { Average = x.Average * scale, Min = x.Min * scale, Max = x.Max * scale })]
            : reading.Points;
        return new ReadingChart(
            $"{reading.DeviceId}/{reading.Reading}",
            string.Join(" · ", name.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(x => DisplayFormatter.FormatPropertyLabel(x, null))),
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
            ToOptions(period, unit));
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

    private static TimeSeriesChartOptions ToOptions(HistoryPeriod period, string? unit)
    {
        var (labelSpacing, labelFormat) = period.Range.TotalDays switch
        {
            <= 1 => (TimeSpan.FromHours(4), "t"),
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
            TooltipTimeLabelFormat = period.Resolution < TimeSpan.FromDays(1) ? "g" : "d",
            TooltipTitleFormat = $"{{{{SERIES_NAME}}}}: {{{{Y_AXIS_VALUE}}}}{(unit is null ? null : $" {unit}")}",
            TooltipSubtitleFormat = "{{X_VALUE}}",
            ShowToolTipsOnTouch = true
        };
    }

    private static string FormatNumber(double value) => value.ToString("#,0.##");

    private void OnTelemetryChanged() => UpdateLive(() =>
    {
        // Every device reports all the time; only a new history changes the page.
        if (_keepers is not null && !ReferenceEquals(history.GetLatest(_keepers, _period), _telemetry) && Refresh())
        {
            StateHasChanged();
        }

        return Task.CompletedTask;
    });

    private void OnDevicesChanged() => UpdateLive(async () =>
    {
        await LoadDevicesAsync();
        Refresh();
        StateHasChanged();
    });

    public void Dispose()
    {
        stateStore.TelemetryChanged -= OnTelemetryChanged;
        stateStore.DevicesChanged -= OnDevicesChanged;
    }

    private sealed record ReadingChart(
        string Key,
        string Title,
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
