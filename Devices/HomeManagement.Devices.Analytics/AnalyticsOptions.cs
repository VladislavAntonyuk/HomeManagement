namespace HomeManagement.Devices.Analytics;

public sealed class AnalyticsOptions
{
    public const string SectionName = "Analytics";

    /// <summary>
    /// Folder of the history database. Defaults to the local application data folder, e.g. ~/.local/share/HomeManagement.Analytics.
    /// </summary>
    public string? DataFolder { get; set; }

    /// <summary>
    /// Time zone the days of the report are counted in.
    /// </summary>
    public string TimeZoneId { get; set; } = "Europe/Kyiv";

    /// <summary>
    /// Local time the report of the previous day is sent at.
    /// </summary>
    public TimeOnly ReportTime { get; set; } = new(4, 0);

    /// <summary>
    /// Language of the report, e.g. uk-UA or en-US.
    /// </summary>
    public string Culture { get; set; } = "en-US";

    /// <summary>
    /// How many past days the report compares a day with, and the forecast is based on.
    /// </summary>
    public int BaselineDays { get; set; } = 7;

    /// <summary>
    /// History older than this is deleted.
    /// </summary>
    public int RetentionDays { get; set; } = 180;

    /// <summary>
    /// Telemetry keys that are not recorded, e.g. the device info heartbeat.
    /// </summary>
    public string[] ExcludedKeys { get; set; } = ["info"];

    /// <summary>
    /// JSON properties that are not recorded, because they are ids or settings rather than readings.
    /// Properties whose name ends with "id" or "url" are never recorded.
    /// </summary>
    public string[] ExcludedProperties { get; set; } = ["serialNumber", "protocol", "pin"];

    /// <summary>
    /// Readings that are recorded for the history but left out of the report, because they are technical details
    /// that would only distract the small language model, e.g. the voltage of a solar panel or of an inverter. The grid voltage is in the report.
    /// The power of each solar input is left out too: dcInputPower is their sum. So is energy, a total that only grows: the report has the energy of the day from the power.
    /// A name matches the end of a JSON path, e.g. current matches solar1.current and acInputCurrent.
    /// </summary>
    public string[] ReportExcludedProperties { get; set; } = ["solar1.power", "solar2.power", "solar1.voltage", "solar2.voltage", "acOutputVoltage", "current", "energy", "timeRemainingSeconds"];

    /// <summary>
    /// MQTT client id the module reads the telemetry of all devices with. It must differ from the device id.
    /// </summary>
    public string RecorderClientId { get; set; } = "analytics-module-recorder";
}
