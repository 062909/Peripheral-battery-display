namespace PeripheralBattery.Core;

public enum VgnFamily
{
    Weisheng = 1,
    Yongjiaxin = 2,
    LdMs = 3,
    Y2 = 4,
    Beiying = 5,
}

public readonly record struct VgnEndpoint(
    VgnFamily Family,
    int VendorId,
    int ProductId,
    ushort UsagePage,
    ushort Usage,
    byte ReportId,
    OfficialLinkKind ListedLink,
    DeviceKind Kind);

/// <summary>
/// Battery frames from the public VGN hub
/// (<c>https://hub.vgnlab.com.cn/</c> → <c>https://drive.vgnlab.com.cn/</c>).
/// Families that do not publish a command and an offset are not here.
/// <c>0x320F:0x5055</c> and <c>0x320F:0x5088</c> are the EVISION collection
/// already read by <see cref="AtkEvisionKeyboard"/> and are not opened again.
/// </summary>
public static class VgnOfficial
{
    public const int TimeoutMs = 1500;

    public static string SourceId(VgnFamily family) => family switch
    {
        VgnFamily.Weisheng => "vgn-weisheng",
        VgnFamily.Yongjiaxin => "vgn-yongjiaxin",
        VgnFamily.LdMs => "vgn-ldms",
        VgnFamily.Y2 => "vgn-y2",
        VgnFamily.Beiying => "vgn-beiying",
        _ => "vgn",
    };

    public static bool TryFind(int vendorId, int productId, int usagePage, int usage, out VgnEndpoint endpoint)
    {
        foreach (var row in Endpoints)
        {
            if (row.VendorId == vendorId && row.ProductId == productId && row.UsagePage == usagePage && row.Usage == usage)
            {
                endpoint = row;
                return true;
            }
        }

        endpoint = default;
        return false;
    }

    public static OfficialResult Read(
        IAtkReportLink link,
        IOfficialFeatureLink? feature,
        int inputReportByteLength,
        int outputReportByteLength,
        int featureReportByteLength,
        VgnEndpoint device,
        CancellationToken cancellationToken,
        Func<long>? nowMs = null,
        int timeoutMs = TimeoutMs)
    {
        return device.Family switch
        {
            VgnFamily.Weisheng => Query(
                link, inputReportByteLength, outputReportByteLength, device.ReportId,
                [0, 0, 26, 6, 0, 0, 0],
                report => TryWeisheng(report, device.ReportId, device.ListedLink, out var parsed) ? parsed : null,
                cancellationToken, nowMs, timeoutMs),
            VgnFamily.Yongjiaxin => Query(
                link, inputReportByteLength, outputReportByteLength, 0,
                YongjiaxinRequest(),
                report => TryYongjiaxin(report, out var parsed) ? parsed : null,
                cancellationToken, nowMs, timeoutMs),
            VgnFamily.LdMs => Query(
                link, inputReportByteLength, outputReportByteLength, device.ReportId,
                LdMsRequest(),
                report => TryLdMs(report, device.ReportId, device.ListedLink, out var parsed) ? parsed : null,
                cancellationToken, nowMs, timeoutMs),
            VgnFamily.Y2 => ReadY2(link, inputReportByteLength, outputReportByteLength, device, cancellationToken, nowMs, timeoutMs),
            VgnFamily.Beiying => device.ListedLink == OfficialLinkKind.Radio24
                ? ReadBeiyingDongle(link, feature, inputReportByteLength, featureReportByteLength, device, cancellationToken, nowMs, timeoutMs)
                : ReadBeiyingWired(feature, featureReportByteLength, device),
            _ => OfficialResult.None,
        };
    }

    /// <summary>
    /// Weisheng <c>getElectricQuantity</c> sends <c>[0,0,26,6,0,0,0]</c> on report 4.
    /// The input handler takes <c>battery = slice(7)[0]</c> when byte 2 is 26.
    /// There is no charging byte.
    /// </summary>
    public static bool TryWeisheng(ReadOnlySpan<byte> report, byte reportId, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, reportId, 8, out var payload) || payload[2] != 26)
            return false;
        result = OfficialResult.Present(payload[7], null, link);
        return true;
    }

    public static byte[] YongjiaxinRequest()
    {
        var buffer = new byte[64];
        buffer[0] = 85;
        buffer[1] = 48;
        return buffer;
    }

    /// <summary>
    /// Yongjiaxin prefixes the command with 85 and sends <c>[48,0,0,0,0,0,0]</c>.
    /// The input view matches byte 1 to 48, then <c>slice(8, 64)</c>.
    /// Byte 9 of the report (slice byte 1) equal to 1 means wired and
    /// <c>battery = null</c>. Otherwise the level is byte 8 and the link is 2.4G.
    /// </summary>
    public static bool TryYongjiaxin(ReadOnlySpan<byte> report, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (report.Length < 10 || report[1] != 48)
            return false;
        if (report[9] == 1)
        {
            result = new(OfficialReadStatus.Ok, null, null);
            return true;
        }

        result = OfficialResult.Present(report[8], null, OfficialLinkKind.Radio24);
        return true;
    }

    public static byte[] LdMsRequest()
    {
        var buffer = new byte[32];
        buffer[0] = 2;
        buffer[1] = 37;
        return buffer;
    }

    /// <summary>
    /// <c>getMsPowerSupply</c> sends <c>[2, 37, 0, 0, 0, 0, 0]</c>.
    /// <c>37 == t[1] &amp;&amp; t[0] == GetDeviceInfo</c> stores <c>t[2]</c>.
    /// The factory link is <c>receiver ? 2.4G : wired</c>, and a missing receiver flag is wired.
    /// </summary>
    public static bool TryLdMs(ReadOnlySpan<byte> report, byte reportId, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, reportId, 3, out var payload) || payload[0] != 2 || payload[1] != 37)
            return false;
        result = OfficialResult.Present(payload[2], null, link);
        return true;
    }

    public static byte[] Y2Command(byte command, byte reportId = 8)
    {
        var buffer = new byte[16];
        buffer[0] = command;
        buffer[15] = 239;
        var sum = 0;
        for (var i = 0; i < buffer.Length - 1; i++)
            sum += buffer[i];
        var crc = (byte)(85 - (sum & 255));
        buffer[15] = (byte)(crc - reportId);
        return buffer;
    }

    /// <summary>
    /// Report 8. <c>DeviceOnLine</c> is 3 and <c>BatteryLevel</c> is 4.
    /// Battery is sent only when the online reply's byte 5 is 1.
    /// The level is byte 5 and charging is byte 6 equal to 1, and only when byte 1 is 0.
    /// </summary>
    public static bool TryY2(ReadOnlySpan<byte> report, byte reportId, byte command, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, reportId, 6, out var payload) || payload[0] != command || payload[1] != 0)
            return false;
        if (command != 4)
            return true;
        if (payload.Length <= 6)
            return false;
        result = OfficialResult.Present(payload[5], payload[6] == 1, link);
        return true;
    }

    public static ReadOnlySpan<byte> BeiyingWiredCommand => [135, 0, 0, 1, 0, 2, 0];

    public static ReadOnlySpan<byte> BeiyingDongleCommand => [74, 1, 0, 0, 0];

    /// <summary>
    /// Wired beiying reads a feature report and takes <c>getUint8(8)</c>.
    /// The WebHID view includes the report id, so index 8 is the same byte
    /// Windows returns from <c>HidD_GetFeature</c>. A missing report is not 0.
    /// </summary>
    public static bool TryBeiyingWired(ReadOnlySpan<byte> featureReport, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (featureReport.Length <= 8)
            return false;
        result = OfficialResult.Present(featureReport[8], null, OfficialLinkKind.Wired);
        return true;
    }

    /// <summary>
    /// Dongle input <c>t[0] == 74</c> and <c>battery = t[4]</c>. No charging byte.
    /// </summary>
    public static bool TryBeiyingDongle(ReadOnlySpan<byte> report, byte reportId, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, reportId, 5, out var payload) || payload[0] != 74)
            return false;
        result = OfficialResult.Present(payload[4], null, OfficialLinkKind.Radio24);
        return true;
    }

    private static OfficialResult ReadY2(
        IAtkReportLink link,
        int inputReportByteLength,
        int outputReportByteLength,
        VgnEndpoint device,
        CancellationToken cancellationToken,
        Func<long>? nowMs,
        int timeoutMs)
    {
        var online = AtkOfficialExchange.Send(
            link,
            inputReportByteLength,
            outputReportByteLength,
            device.ReportId,
            Y2Command(3, device.ReportId),
            report => TryY2(report, device.ReportId, 3, device.ListedLink, out _),
            cancellationToken,
            nowMs,
            timeoutMs,
            out var onlineReport);
        if (online == AtkExchangePhase.SendFailed)
            return OfficialResult.FailedToSend;
        if (online != AtkExchangePhase.Accepted || onlineReport is null
            || !TryPayload(onlineReport, device.ReportId, 6, out var onlineView)
            || onlineView[5] != 1)
            return new(OfficialReadStatus.Ok, null, null);

        var battery = AtkOfficialExchange.Send(
            link,
            inputReportByteLength,
            outputReportByteLength,
            device.ReportId,
            Y2Command(4, device.ReportId),
            report => TryY2(report, device.ReportId, 4, device.ListedLink, out _),
            cancellationToken,
            nowMs,
            timeoutMs,
            out var batteryReport);
        if (battery == AtkExchangePhase.SendFailed)
            return OfficialResult.FailedToSend;
        if (battery != AtkExchangePhase.Accepted || batteryReport is null
            || !TryY2(batteryReport, device.ReportId, 4, device.ListedLink, out var result))
            return OfficialResult.None;
        return result;
    }

    private static OfficialResult ReadBeiyingWired(IOfficialFeatureLink? feature, int featureReportByteLength, VgnEndpoint device)
    {
        if (feature is null || featureReportByteLength <= 8)
            return OfficialResult.FailedToSend;
        if (!feature.SetFeature(device.ReportId, BeiyingWiredCommand, featureReportByteLength))
            return OfficialResult.FailedToSend;
        if (!feature.GetFeature(device.ReportId, featureReportByteLength, out var report) || report is null)
            return OfficialResult.None;
        return TryBeiyingWired(report, out var result) ? result : OfficialResult.None;
    }

    private static OfficialResult ReadBeiyingDongle(
        IAtkReportLink link,
        IOfficialFeatureLink? feature,
        int inputReportByteLength,
        int featureReportByteLength,
        VgnEndpoint device,
        CancellationToken cancellationToken,
        Func<long>? nowMs,
        int timeoutMs)
    {
        if (feature is null || featureReportByteLength < 1 + BeiyingDongleCommand.Length)
            return OfficialResult.FailedToSend;
        if (!feature.SetFeature(device.ReportId, BeiyingDongleCommand, featureReportByteLength))
            return OfficialResult.FailedToSend;
        return Query(
            link,
            inputReportByteLength,
            outputReportByteLength: 0,
            reportId: 0,
            payload: [],
            report => TryBeiyingDongle(report, device.ReportId, out var parsed) ? parsed : null,
            cancellationToken,
            nowMs,
            timeoutMs,
            listenOnly: true);
    }

    private static OfficialResult Query(
        IAtkReportLink link,
        int inputReportByteLength,
        int outputReportByteLength,
        byte reportId,
        ReadOnlySpan<byte> payload,
        Func<byte[], OfficialResult?> parse,
        CancellationToken cancellationToken,
        Func<long>? nowMs,
        int timeoutMs,
        bool listenOnly = false)
    {
        if (listenOnly)
            return Listen(link, inputReportByteLength, parse, cancellationToken, nowMs, timeoutMs);
        var phase = AtkOfficialExchange.Send(
            link,
            inputReportByteLength,
            outputReportByteLength,
            reportId,
            payload,
            report => parse(report) is not null,
            cancellationToken,
            nowMs,
            timeoutMs,
            out var report);
        if (phase == AtkExchangePhase.SendFailed)
            return OfficialResult.FailedToSend;
        if (phase != AtkExchangePhase.Accepted || report is null)
            return OfficialResult.None;
        return parse(report) ?? OfficialResult.None;
    }

    private static OfficialResult Listen(
        IAtkReportLink link,
        int inputReportByteLength,
        Func<byte[], OfficialResult?> parse,
        CancellationToken cancellationToken,
        Func<long>? nowMs,
        int timeoutMs)
    {
        if (inputReportByteLength <= 0)
            return OfficialResult.None;
        var now = nowMs ?? (() => Environment.TickCount64);
        var deadline = now() + timeoutMs;
        link.FlushInput();
        if (!link.ArmRead())
            return OfficialResult.None;
        OfficialResult? rejected = null;
        while (deadline - now() > 0 && !cancellationToken.IsCancellationRequested)
        {
            var remaining = (int)Math.Min(int.MaxValue, deadline - now());
            if (remaining <= 0)
                break;
            if (link.WaitRead(remaining, out var report) && report is { Length: > 0 })
            {
                var parsed = parse(report);
                if (parsed is { Status: OfficialReadStatus.Ok } ok)
                    return ok;
                if (parsed is { Status: OfficialReadStatus.OutOfRange } bad)
                    rejected = bad;
            }

            if (deadline - now() <= 0 || cancellationToken.IsCancellationRequested)
                break;
            link.ArmRead();
        }

        return rejected ?? OfficialResult.None;
    }

    private static bool TryPayload(ReadOnlySpan<byte> report, byte reportId, int minPayload, out ReadOnlySpan<byte> payload)
    {
        if (reportId != 0 && report.Length >= minPayload + 1 && report[0] == reportId)
        {
            payload = report[1..];
            return payload.Length >= minPayload;
        }

        if (report.Length >= minPayload && (reportId == 0 || report[0] != reportId))
        {
            payload = report;
            return true;
        }

        payload = default;
        return false;
    }

    private static readonly VgnEndpoint[] Endpoints =
    [
        new(VgnFamily.Weisheng, 14139, 4136, 65308, 146, 4, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Weisheng, 14139, 4137, 65308, 146, 4, OfficialLinkKind.Radio24, DeviceKind.Keyboard),
        new(VgnFamily.Yongjiaxin, 14391, 16450, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 4097, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 6657, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 4099, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 6659, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 4106, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 6665, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 4107, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 6666, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 4119, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 6676, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 4121, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Yongjiaxin, 14621, 6678, 65281, 16, 0, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.LdMs, 14621, 4123, 65440, 2, 160, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.LdMs, 14621, 6680, 65440, 2, 160, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.LdMs, 14621, 4142, 65440, 2, 160, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.LdMs, 14621, 6698, 65440, 2, 160, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.LdMs, 14621, 4151, 65440, 2, 160, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.LdMs, 14621, 6697, 65440, 2, 160, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64317, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64318, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64329, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64330, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64331, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64339, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64338, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64341, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64340, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64343, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64342, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64345, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64344, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4101, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 6661, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4125, 65282, 2, 8, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 6682, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4148, 65282, 2, 8, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 6703, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4146, 65282, 2, 8, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4141, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4152, 65282, 2, 8, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 6706, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4150, 65282, 2, 8, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 6705, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4149, 65282, 2, 8, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 6704, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 4153, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 14621, 6707, 65282, 2, 8, OfficialLinkKind.Wired, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 62737, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64337, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 64336, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 62722, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 62730, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 62731, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 62723, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 62725, 65282, 2, 8, OfficialLinkKind.Radio24, DeviceKind.Mouse),
        new(VgnFamily.Y2, 13652, 62726, 65282, 2, 8, OfficialLinkKind.Unknown, DeviceKind.Mouse),
        new(VgnFamily.Beiying, 9610, 590, 65280, 1, 9, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 9610, 591, 65282, 2, 19, OfficialLinkKind.Radio24, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 9610, 638, 65280, 1, 9, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 9610, 639, 65282, 2, 19, OfficialLinkKind.Radio24, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 9610, 268, 65280, 1, 6, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 13652, 64009, 65282, 2, 19, OfficialLinkKind.Radio24, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 9610, 618, 65280, 1, 9, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 9610, 635, 65282, 2, 19, OfficialLinkKind.Radio24, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 14621, 8195, 65280, 1, 9, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 14621, 10753, 65282, 2, 19, OfficialLinkKind.Radio24, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 14621, 8196, 65280, 1, 9, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 14621, 8197, 65280, 1, 9, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 14621, 8198, 65280, 1, 9, OfficialLinkKind.Wired, DeviceKind.Keyboard),
        new(VgnFamily.Beiying, 14621, 10754, 65282, 2, 19, OfficialLinkKind.Radio24, DeviceKind.Keyboard),
    ];
}
