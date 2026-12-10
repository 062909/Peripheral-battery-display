namespace PeripheralBattery.Core;

/// <summary>
/// MCHOSE NewMouse battery from the public driver
/// (<c>cdn.mchose.com.cn</c> <c>main-D9jQQxmj.js</c>).
/// Active read is command <c>0x0900</c> on report id 77.
/// After the payload is matched, <c>slice(7)</c> then
/// <c>chargeStatus</c> is byte 11 and <c>batteryLevel</c> is byte 12.
/// A level of 0 is retried the way <c>readDeviceInfo</c> retries.
/// It is not replaced with 100. Unsolicited <c>0x0600</c> treats percent 0
/// as a disconnect and does not show it.
/// Wireless product ids are <c>[4116, 4120, 4124, 4118, 4125]</c>.
/// Every other id on <c>newMouseFilters</c> is wired.
/// G-series, keyboards, and headsets are not on this filter.
/// </summary>
public static class MchoseOfficial
{
    public const int VendorId = 0x3837;
    public const byte ReportId = 0x4D;
    public const ushort PageFf01 = 0xFF01;
    public const ushort PageFf0B = 0xFF0B;
    public const int TimeoutMs = 1200;
    public const int ZeroRetries = 3;
    public const string SourceId = "mchose-newmouse";

    private static readonly int[] WirelessProductIds = [4116, 4120, 4124, 4118, 4125];

    private static readonly int[] ProductIds =
    [
        4116, 4120, 4118, 4125,
        16437, 16422, 16436, 16443, 16423, 16424,
        16432, 16433, 16434, 16445, 16435, 16442,
        16439, 16440, 16426, 16446,
    ];

    public static bool Matches(int vendorId, int productId, int usagePage) =>
        vendorId == VendorId
        && (usagePage == PageFf01 || usagePage == PageFf0B)
        && ProductIds.Contains(productId);

    public static OfficialLinkKind Link(int productId) =>
        WirelessProductIds.Contains(productId) ? OfficialLinkKind.Radio24 : OfficialLinkKind.Wired;

    public static byte[] InfoCommand()
    {
        var frame = new byte[64];
        frame[0] = ReportId;
        frame[1] = 1;
        frame[2] = 1;
        frame[4] = 0x00;
        frame[5] = 0x09;
        var xor = 0;
        for (var i = 2; i <= 7; i++)
            xor ^= frame[i];
        frame[8] = (byte)xor;
        return frame;
    }

    public static ReadOnlySpan<byte> InfoPayload(byte[] command) => command.AsSpan(1);

    public static OfficialResult Read(
        IAtkReportLink link,
        int inputReportByteLength,
        int outputReportByteLength,
        int productId,
        CancellationToken cancellationToken,
        Func<long>? nowMs = null,
        int timeoutMs = TimeoutMs)
    {
        var linkKind = Link(productId);
        var command = InfoCommand();
        OfficialResult lastZero = OfficialResult.None;
        var attempts = 1 + ZeroRetries;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var phase = AtkOfficialExchange.Send(
                link,
                inputReportByteLength,
                outputReportByteLength,
                ReportId,
                InfoPayload(command),
                report => TryInfo(report, linkKind, out _),
                cancellationToken,
                nowMs,
                timeoutMs,
                out var report);
            if (phase == AtkExchangePhase.SendFailed)
                return OfficialResult.FailedToSend;
            if (phase != AtkExchangePhase.Accepted || report is null || !TryInfo(report, linkKind, out var parsed))
                return lastZero.Status == OfficialReadStatus.Ok ? lastZero : OfficialResult.None;
            if (parsed.Percent is > 0 || parsed.Status != OfficialReadStatus.Ok)
                return parsed;
            lastZero = parsed;
        }

        return lastZero.Status == OfficialReadStatus.Ok ? lastZero : OfficialResult.None;
    }

    /// <summary>
    /// Match <c>"0x" + byte[4] + byte[3] === "0x0900"</c>, then slice(7).
    /// </summary>
    public static bool TryInfo(ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, out var payload) || payload.Length < 20)
            return false;
        if (payload[3] != 0x00 || payload[4] != 0x09)
            return false;
        var charging = payload[18] == 1;
        result = OfficialResult.Present(payload[19], charging, link);
        return true;
    }

    /// <summary>
    /// Unsolicited <c>0x0600</c>. Bit 1 of slice(7)[0] carries the percent at
    /// slice(7)[3]. Zero means the hub drops the link, so it is not a level.
    /// Bit 1 of slice(7)[1] carries <c>chargeStatus</c> at slice(7)[12].
    /// </summary>
    public static bool TryPush(ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, out var payload) || payload.Length < 11)
            return false;
        if (payload[3] != 0x00 || payload[4] != 0x06)
            return false;
        var body = payload[7..];
        if (body.Length < 4 || (body[0] & 0x02) == 0)
            return false;
        if (body[3] == 0)
            return false;
        bool? charging = null;
        if (body.Length > 12 && (body[1] & 0x02) != 0)
            charging = body[12] == 1;
        result = OfficialResult.Present(body[3], charging, link);
        return true;
    }

    private static bool TryPayload(ReadOnlySpan<byte> report, out ReadOnlySpan<byte> payload)
    {
        if (report.Length >= 6 && report[0] == ReportId)
        {
            payload = report[1..];
            return true;
        }

        if (report.Length >= 5 && report[0] != ReportId)
        {
            payload = report;
            return true;
        }

        payload = default;
        return false;
    }
}
