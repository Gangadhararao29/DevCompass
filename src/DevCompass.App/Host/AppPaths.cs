namespace DevCompass.App.Host;

public sealed record AppPaths
{
    public string DataDirectory { get; }
    public string LogsDirectory { get; }

    public AppPaths(string? dataDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DevCompass")
            : Path.GetFullPath(dataDirectory);

        LogsDirectory = Path.Combine(DataDirectory, "logs");
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}
