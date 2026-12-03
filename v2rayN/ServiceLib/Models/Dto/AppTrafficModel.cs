namespace ServiceLib.Models.Dto;

public class AppTrafficModel
{
    public string ProcessKey { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string ProcessPath { get; set; } = string.Empty;
    public int ActiveConnections { get; set; }
    public ulong UploadSpeed { get; set; }
    public ulong DownloadSpeed { get; set; }
    public ulong UploadTotal { get; set; }
    public ulong DownloadTotal { get; set; }
    public ulong TotalTraffic => UploadTotal + DownloadTotal;
    public string UploadSpeedDisplay { get; set; } = string.Empty;
    public string DownloadSpeedDisplay { get; set; } = string.Empty;
    public string UploadTrafficDisplay { get; set; } = string.Empty;
    public string DownloadTrafficDisplay { get; set; } = string.Empty;
    public string TotalTrafficDisplay { get; set; } = string.Empty;
    public DateTime LastActiveTime { get; set; }
    public string LastActiveDisplay { get; set; } = string.Empty;
}

public record AppTrafficSummary(
    int AppCount,
    int ActiveConnections,
    ulong UploadSpeed,
    ulong DownloadSpeed,
    ulong UploadTotal,
    ulong DownloadTotal);

public record AppTrafficReport(
    List<AppTrafficModel> Items,
    AppTrafficSummary Summary);
