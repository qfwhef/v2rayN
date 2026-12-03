namespace ServiceLib.Models.Dto;

public class ClashConnectionModel
{
    public string? Id { get; set; }
    public string? Network { get; set; }
    public string? Type { get; set; }
    public string? Host { get; set; }
    public ulong Upload { get; set; }
    public ulong Download { get; set; }
    public ulong UploadSpeed { get; set; }
    public ulong DownloadSpeed { get; set; }
    public string? UploadTraffic { get; set; }
    public string? DownloadTraffic { get; set; }
    public string? UploadSpeedDisplay { get; set; }
    public string? DownloadSpeedDisplay { get; set; }
    public double Time { get; set; }
    public string? Elapsed { get; set; }
    public string? Chain { get; set; }
    public string? ProcessName { get; set; }
    public string? ProcessPath { get; set; }
}
