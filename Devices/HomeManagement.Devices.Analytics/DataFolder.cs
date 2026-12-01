namespace HomeManagement.Devices.Analytics;

/// <summary>
/// The folder of the history database and the files of the module.
/// </summary>
public sealed class DataFolder
{
    public DataFolder(AnalyticsOptions options)
    {
        Path = string.IsNullOrWhiteSpace(options.DataFolder)
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HomeManagement.Analytics")
            : options.DataFolder;
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }
}
