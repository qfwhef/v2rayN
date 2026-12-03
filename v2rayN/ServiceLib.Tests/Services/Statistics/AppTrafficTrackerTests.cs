namespace ServiceLib.Tests.Services.Statistics;

public class AppTrafficTrackerTests
{
    private static ConnectionItem CreateConnection(
        string id,
        string? processPath,
        ulong upload,
        ulong download,
        List<string>? chains = null,
        string? process = null,
        string? type = "tun",
        string? sourceIp = "172.18.0.1")
    {
        return new ConnectionItem
        {
            id = id,
            upload = upload,
            download = download,
            start = new DateTime(2026, 1, 1, 12, 0, 0),
            chains = chains ?? [Global.ProxyTag],
            rule = "final",
            metadata = new MetadataItem
            {
                network = "tcp",
                type = type,
                sourceIP = sourceIp,
                destinationIP = "1.1.1.1",
                destinationPort = "443",
                host = "example.com",
                process = process,
                processPath = processPath,
            },
        };
    }

    [Test]
    public async Task ProcessSnapshot_ShouldAggregateByProcessCaseInsensitiveAndPreserveClosedConnections()
    {
        var tracker = new AppTrafficTracker(() => "Unknown");
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        var t1 = t0.AddSeconds(1);
        var t2 = t1.AddSeconds(1);

        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("c1", @"C:\Program Files\Google\Chrome\Application\chrome.exe", 1000, 4000),
                CreateConnection("c2", @"c:\program files\google\chrome\application\chrome.exe", 500, 2000),
            ]
        }, t0);

        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("c1", @"C:\Program Files\Google\Chrome\Application\chrome.exe", 2500, 10000),
                // c2 closed before t1
            ]
        }, t1);

        var reportAtT1 = tracker.GetReport(EAppTrafficFilter.All);
        await reportAtT1.Items.Count.Should().BeEqualTo(1);
        var chrome = reportAtT1.Items[0];
        await chrome.ProcessName.Should().BeEqualTo("chrome.exe");
        await chrome.ActiveConnections.Should().BeEqualTo(1);
        await chrome.UploadTotal.Should().BeEqualTo(3000UL);
        await chrome.DownloadTotal.Should().BeEqualTo(12000UL);
        await chrome.UploadSpeed.Should().BeEqualTo(1500UL);
        await chrome.DownloadSpeed.Should().BeEqualTo(6000UL);

        // All connections closed at t2: totals remain preserved, speeds and active connections drop to 0.
        tracker.ProcessSnapshot(new ClashConnections { connections = [] }, t2);
        var reportAtT2 = tracker.GetReport(EAppTrafficFilter.All);
        await reportAtT2.Items.Count.Should().BeEqualTo(1);
        await reportAtT2.Items[0].ActiveConnections.Should().BeEqualTo(0);
        await reportAtT2.Items[0].UploadTotal.Should().BeEqualTo(3000UL);
        await reportAtT2.Items[0].DownloadTotal.Should().BeEqualTo(12000UL);
        await reportAtT2.Items[0].UploadSpeed.Should().BeEqualTo(0UL);
        await reportAtT2.Items[0].DownloadSpeed.Should().BeEqualTo(0UL);
    }

    [Test]
    public async Task GetReport_ShouldFilterProxyAndDirectTrafficIndependently()
    {
        var tracker = new AppTrafficTracker(() => "Unknown");
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);

        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("p1", @"C:\Apps\chrome.exe", 100, 500, [Global.ProxyTag]),
                CreateConnection("d1", @"C:\Apps\chrome.exe", 200, 800, [Global.DirectTag]),
                CreateConnection("d2", @"C:\Apps\wechat.exe", 300, 900, ["DIRECT", "Match"]),
            ]
        }, t0);

        var proxyReport = tracker.GetReport(EAppTrafficFilter.Proxy);
        await proxyReport.Items.Count.Should().BeEqualTo(1);
        await proxyReport.Items[0].ProcessName.Should().BeEqualTo("chrome.exe");
        await proxyReport.Items[0].UploadTotal.Should().BeEqualTo(100UL);
        await proxyReport.Items[0].DownloadTotal.Should().BeEqualTo(500UL);
        await proxyReport.Items[0].ActiveConnections.Should().BeEqualTo(1);

        var directReport = tracker.GetReport(EAppTrafficFilter.Direct);
        await directReport.Items.Count.Should().BeEqualTo(2);
        await directReport.Summary.UploadTotal.Should().BeEqualTo(500UL);
        await directReport.Summary.DownloadTotal.Should().BeEqualTo(1700UL);

        var allReport = tracker.GetReport(EAppTrafficFilter.All);
        await allReport.Items.Count.Should().BeEqualTo(2);
        await allReport.Summary.UploadTotal.Should().BeEqualTo(600UL);
        await allReport.Summary.DownloadTotal.Should().BeEqualTo(2200UL);
        await allReport.Summary.ActiveConnections.Should().BeEqualTo(3);
    }

    [Test]
    public async Task Reset_ShouldClearTotalsWithoutSpikeFromOpenConnections()
    {
        var tracker = new AppTrafficTracker(() => "Unknown");
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        var t1 = t0.AddSeconds(1);

        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("long-conn", @"C:\Apps\downloader.exe", 50_000, 500_000),
            ]
        }, t0);

        tracker.Reset();
        var afterReset = tracker.GetReport(EAppTrafficFilter.All);
        await afterReset.Items.Count.Should().BeEqualTo(0);

        // Next tick with only +1000 bytes downloaded on the same open connection.
        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("long-conn", @"C:\Apps\downloader.exe", 50_200, 501_000),
            ]
        }, t1);

        var afterNextTick = tracker.GetReport(EAppTrafficFilter.All);
        await afterNextTick.Items.Count.Should().BeEqualTo(1);
        await afterNextTick.Items[0].UploadTotal.Should().BeEqualTo(200UL);
        await afterNextTick.Items[0].DownloadTotal.Should().BeEqualTo(1000UL);
        await afterNextTick.Items[0].UploadSpeed.Should().BeEqualTo(200UL);
        await afterNextTick.Items[0].DownloadSpeed.Should().BeEqualTo(1000UL);
    }

    [Test]
    public async Task ClearActiveState_ShouldNotDoubleCountOnReconnect()
    {
        var tracker = new AppTrafficTracker(() => "Unknown");
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        var t1 = t0.AddSeconds(2);

        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("c1", @"C:\Apps\video.exe", 1000, 100_000),
            ]
        }, t0);

        var hadActive = tracker.ClearActiveState();
        await hadActive.Should().BeTrue();

        var whileDisconnected = tracker.GetReport(EAppTrafficFilter.All);
        await whileDisconnected.Items[0].DownloadSpeed.Should().BeEqualTo(0UL);
        await whileDisconnected.Items[0].ActiveConnections.Should().BeEqualTo(0);
        await whileDisconnected.Items[0].DownloadTotal.Should().BeEqualTo(100_000UL);

        // Reconnect and receive updated counters for the same open connection.
        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("c1", @"C:\Apps\video.exe", 1500, 105_000),
            ]
        }, t1);

        var afterReconnect = tracker.GetReport(EAppTrafficFilter.All);
        await afterReconnect.Items[0].UploadTotal.Should().BeEqualTo(1500UL);
        await afterReconnect.Items[0].DownloadTotal.Should().BeEqualTo(105_000UL);
    }

    [Test]
    public async Task ProcessSnapshot_ShouldHandleCounterDecreaseWithoutUnderflow()
    {
        var tracker = new AppTrafficTracker(() => "Unknown");
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        var t1 = t0.AddSeconds(1);

        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("c1", @"C:\Apps\app.exe", 5000, 10000),
            ]
        }, t0);

        tracker.ProcessSnapshot(new ClashConnections
        {
            connections =
            [
                CreateConnection("c1", @"C:\Apps\app.exe", 300, 600),
            ]
        }, t1);

        var report = tracker.GetReport(EAppTrafficFilter.All);
        await report.Items[0].UploadTotal.Should().BeEqualTo(5300UL);
        await report.Items[0].DownloadTotal.Should().BeEqualTo(10600UL);
    }

    [Test]
    public async Task ResolveProcessIdentity_ShouldHandleProcessPathProcessNameLanAndUnknown()
    {
        var win = AppTrafficTracker.ResolveProcessIdentity(
            new MetadataItem { processPath = @"C:\Tools\curl.exe" }, "Unknown");
        await win.Name.Should().BeEqualTo("curl.exe");
        await win.Path.Should().BeEqualTo(@"C:\Tools\curl.exe");

        var unix = AppTrafficTracker.ResolveProcessIdentity(
            new MetadataItem { processPath = "/usr/bin/firefox" }, "Unknown");
        await unix.Name.Should().BeEqualTo("firefox");
        await unix.Path.Should().BeEqualTo("/usr/bin/firefox");

        var lan = AppTrafficTracker.ResolveProcessIdentity(
            new MetadataItem { type = "mixed", sourceIP = "192.168.1.42" }, "Unknown");
        await lan.Name.Should().BeEqualTo("LAN (192.168.1.42)");

        var tunUnknown = AppTrafficTracker.ResolveProcessIdentity(
            new MetadataItem { type = "tun", sourceIP = "172.18.0.1" }, "Unknown");
        await tunUnknown.Key.Should().BeEqualTo(AppTrafficTracker.UnknownProcessKey);
        await tunUnknown.Name.Should().BeEqualTo("Unknown");
    }

    [Test]
    public async Task HumanFyBytesAndSpeed_ShouldFormatUnitsAccurately()
    {
        await Utils.HumanFyBytes(0UL).Should().BeEqualTo("0 B");
        await Utils.HumanFyBytes(512UL).Should().BeEqualTo("512 B");
        await Utils.HumanFyBytes(1024UL).Should().BeEqualTo("1.0 KB");
        await Utils.HumanFyBytes(1536UL).Should().BeEqualTo("1.5 KB");
        await Utils.HumanFyBytes(1024UL * 1024UL * 2UL).Should().BeEqualTo("2.0 MB");
        await Utils.HumanFySpeed(2048UL).Should().BeEqualTo("2.0 KB/s");
    }
}
