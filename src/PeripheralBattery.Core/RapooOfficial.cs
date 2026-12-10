namespace PeripheralBattery.Core;

public enum RapooFamily
{
    Nrf54 = 1,
    Lm20 = 2,
    Ch584 = 3,
    Ch585 = 4,
    Telink8273 = 5,
    Telink8373 = 6,
    TelinkA83 = 7,
    TelinkV700 = 8,
    Gcome = 9,
    Ap3228 = 10,
}

public readonly record struct RapooEndpoint(
    RapooFamily Family,
    int VendorId,
    int ProductId,
    ushort UsagePage,
    ushort Usage,
    OfficialLinkKind ListedLink,
    DeviceKind Kind);

/// <summary>
/// Battery frames from the public Rapoo hub
/// (<c>https://hub.rapoo.cn/</c>, <c>index-HdBNvFCk.js</c>).
/// Each driver stays on its own report. A level above 100 is not clamped.
/// Status 0 is not a percentage. Single-PID models stay unmarked unless the
/// product string says Receiver or Dongle, or the class hardcodes wireless
/// (Telink 8373).
/// </summary>
public static class RapooOfficial
{
    public const byte NrfReportId = 7;
    public const byte Lm20ReportId = 7;
    public const byte Ch584ReportId = 8;
    public const byte Ch585ReportId = 6;
    public const byte Telink8273ReportId = 187;
    public const byte Telink8273Marker = 0xB0;
    public const byte Telink8373ReportId = 188;
    public const byte TelinkKeyboardReportId = 186;
    public const byte ApReportId = 4;
    public const byte ApBatteryCommand = 173;
    public const int ListenTimeoutMs = 1500;
    public const int QueryTimeoutMs = 2000;

    public static string SourceId(RapooFamily family) => family switch
    {
        RapooFamily.Nrf54 => "rapoo-nrf54",
        RapooFamily.Lm20 => "rapoo-lm20",
        RapooFamily.Ch584 => "rapoo-ch584",
        RapooFamily.Ch585 => "rapoo-ch585",
        RapooFamily.Telink8273 => "rapoo-telink8273",
        RapooFamily.Telink8373 => "rapoo-telink8373",
        RapooFamily.TelinkA83 => "rapoo-telink-a83",
        RapooFamily.TelinkV700 => "rapoo-telink-v700",
        RapooFamily.Gcome => "rapoo-gcome",
        RapooFamily.Ap3228 => "rapoo-3228",
        _ => "rapoo",
    };

    public static OfficialResult Read(
        IAtkReportLink link,
        int inputReportByteLength,
        int outputReportByteLength,
        RapooEndpoint device,
        CancellationToken cancellationToken,
        Func<long>? nowMs = null,
        int? timeoutMs = null)
    {
        if (device.Family == RapooFamily.Ap3228)
            return ReadAp3228(link, inputReportByteLength, outputReportByteLength, device.ListedLink, cancellationToken, nowMs, timeoutMs ?? QueryTimeoutMs);
        var wait = timeoutMs ?? ListenTimeoutMs;
        return Listen(link, inputReportByteLength, report => TryParse(device.Family, report, device.ListedLink, out var parsed) ? parsed : null, cancellationToken, nowMs, wait);
    }

    public static bool TryParse(RapooFamily family, ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        return family switch
        {
            RapooFamily.Nrf54 => TryUserBytes(report, NrfReportId, link, out result),
            RapooFamily.Lm20 => TryUserBytes(report, Lm20ReportId, link, out result),
            RapooFamily.Ch584 => TryUserBytes(report, Ch584ReportId, link, out result),
            RapooFamily.Ch585 => TryCh585(report, link, out result),
            RapooFamily.Telink8273 => TryTelink8273(report, link, out result),
            RapooFamily.Telink8373 => TryTelink8373(report, link, out result),
            RapooFamily.TelinkV700 => TryTelinkV700(report, link, out result),
            RapooFamily.TelinkA83 => TryTelinkA83(report, link, out result),
            RapooFamily.Gcome => TryGcome(report, out result),
            _ => false,
        };
    }

    /// <summary>
    /// <c>Cy</c> / <c>parseUserCustomData</c> on report 7 or 8:
    /// <c>batStatus</c> is byte 6 and <c>batPercent</c> is byte 7.
    /// Status 1 shows the level and is not charging. Status 2 or 3 is charging.
    /// Status 0 is not a level.
    /// </summary>
    public static bool TryUserBytes(ReadOnlySpan<byte> report, byte reportId, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, reportId, 8, out var payload))
            return false;
        var status = payload[6];
        var percent = payload[7];
        if (status is not (1 or 2 or 3))
            return false;
        result = OfficialResult.Present(percent, status is 2 or 3, link);
        return true;
    }

    /// <summary>
    /// CH585M <c>parseUserCustomData</c> after event byte 1:
    /// <c>batPercent = e[8]</c>, <c>batStatus = (e[7] &lt;&lt; 8 | e[6]) &gt;&gt; 14 &amp; 3</c>.
    /// The control report id on this keyboard is 6.
    /// </summary>
    public static bool TryCh585(ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, Ch585ReportId, 10, out var payload) || payload[0] != 1)
            return false;
        var word = (payload[8] << 8) | payload[7];
        var status = (word >> 14) & 3;
        if (status is not (1 or 2 or 3))
            return false;
        result = OfficialResult.Present(payload[9], status is 2 or 3, link);
        return true;
    }

    /// <summary>
    /// Telink 8273 input <c>0xBB</c>, marker <c>0xB0</c>. Byte 4 is 0 or 1.
    /// Byte 5 is the percent and must be at most 100. There is no charge bit.
    /// A wired link still publishes the percent when the flag is 0, because
    /// the class forces <c>batStatus</c> to 2. A wireless invalid flag does not.
    /// </summary>
    public static bool TryTelink8273(ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, Telink8273ReportId, 6, out var payload))
            return false;
        if (payload[0] != Telink8273Marker)
            return false;
        var flag = payload[4];
        if (flag is not (0 or 1))
            return false;
        if (payload[5] > 100)
        {
            result = new(OfficialReadStatus.OutOfRange, null, null);
            return true;
        }

        if (flag == 0 && link != OfficialLinkKind.Wired)
            return false;
        result = OfficialResult.Present(payload[5], false, link);
        return true;
    }

    /// <summary>
    /// Telink 8373 input <c>0xBC</c>. Byte 4 is 0 invalid, 1 valid, or 2 charging.
    /// Byte 5 is the percent. <c>0xFF</c> at byte 0 is an EEPROM ack, not a level.
    /// The class sets <c>connectionType</c> to 165, so the link is 2.4G.
    /// </summary>
    public static bool TryTelink8373(ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, Telink8373ReportId, 8, out var payload) || payload[0] == 0xFF)
            return false;
        var flag = payload[4];
        if (flag is not (0 or 1 or 2))
            return false;
        if (payload[5] > 100)
        {
            result = new(OfficialReadStatus.OutOfRange, null, null);
            return true;
        }

        if (flag == 0)
            return false;
        result = OfficialResult.Present(payload[5], flag == 2, link);
        return true;
    }

    /// <summary>
    /// V700 <c>parseV700UserCustomData</c> on event 1. Status is byte 6 unless
    /// it is above 2, which the hub stores as 0 and does not show. Percent is byte 7.
    /// </summary>
    public static bool TryTelinkV700(ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, TelinkKeyboardReportId, 8, out var payload) || payload[0] != 1)
            return false;
        var status = payload[6] > 2 ? 0 : payload[6];
        if (status is not (1 or 2))
            return false;
        result = OfficialResult.Present(payload[7], status == 2, link);
        return true;
    }

    /// <summary>
    /// A83 Air has no <c>input-report</c> type <c>V700</c>, so it uses the other
    /// <c>parseUserCustomData</c>. The long form (at least 15 bytes after the
    /// event) takes <c>batStatus</c> from the function word. The short form
    /// forces status 0 and is not shown.
    /// </summary>
    public static bool TryTelinkA83(ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, TelinkKeyboardReportId, 16, out var payload) || payload[0] != 1)
            return false;
        var word = (payload[10] << 8) | payload[9];
        var status = (word >> 14) & 3;
        if (status is not (1 or 2 or 3))
            return false;
        result = OfficialResult.Present(payload[8], status is 2 or 3, link);
        return true;
    }

    /// <summary>
    /// GCOME <c>GL</c>: bytes <c>250, 251, 7</c>, charging code at 4, percent at 5.
    /// Charging is <c>chargingCode &gt; 0</c>. These keyboards are single-PID,
    /// so the link stays unmarked. A wrapped 64-byte device frame is accepted
    /// when its payload is that same notice.
    /// </summary>
    public static bool TryGcome(ReadOnlySpan<byte> report, out OfficialResult result)
    {
        if (TryGl(report, out result))
            return true;
        if (report.Length == 64 && TryGcomePayload(report, out var data) && TryGl(data, out result))
            return true;
        if (report.Length == 65 && TryGcomePayload(report[1..], out data) && TryGl(data, out result))
            return true;
        result = OfficialResult.None;
        return false;
    }

    public static byte[] Ap3228Request()
    {
        var payload = new byte[63];
        payload[2] = ApBatteryCommand;
        payload[3] = 6;
        var sum = 0;
        for (var i = 2; i < payload.Length; i++)
            sum = (sum + payload[i]) & 0xFFFF;
        payload[0] = (byte)sum;
        payload[1] = (byte)(sum >> 8);
        return payload;
    }

    public static bool TryAp3228(ReadOnlySpan<byte> report, OfficialLinkKind link, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (!TryPayload(report, ApReportId, 9, out var payload))
            return false;
        if (payload[2] != ApBatteryCommand || payload[6] != 0)
            return false;
        var length = payload[3];
        if (length < 2 || payload.Length < 7 + length)
            return false;
        var level = payload[7];
        var charge = payload[8];
        if (charge is not (0 or 1))
            return false;
        result = OfficialResult.Present(level, charge == 1, link);
        return true;
    }

    private static OfficialResult ReadAp3228(
        IAtkReportLink link,
        int inputReportByteLength,
        int outputReportByteLength,
        OfficialLinkKind listed,
        CancellationToken cancellationToken,
        Func<long>? nowMs,
        int timeoutMs)
    {
        var phase = AtkOfficialExchange.Send(
            link,
            inputReportByteLength,
            outputReportByteLength,
            ApReportId,
            Ap3228Request(),
            report => TryAp3228(report, listed, out _),
            cancellationToken,
            nowMs,
            timeoutMs,
            out var report);
        if (phase == AtkExchangePhase.SendFailed)
            return OfficialResult.FailedToSend;
        if (phase != AtkExchangePhase.Accepted || report is null || !TryAp3228(report, listed, out var result))
            return OfficialResult.None;
        return result;
    }

    private static bool TryGl(ReadOnlySpan<byte> data, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (data.Length < 6 || data[0] != 250 || data[1] != 251 || data[2] != 7)
            return false;
        result = OfficialResult.Present(data[5], data[4] > 0, OfficialLinkKind.Unknown);
        return true;
    }

    /// <summary><c>G3</c> device flag 170, 64 bytes. Key at byte 2 xors the tail.</summary>
    public static bool TryGcomePayload(ReadOnlySpan<byte> frame, out byte[] data)
    {
        data = [];
        if (frame.Length != 64)
            return false;
        var copy = frame.ToArray();
        var key = copy[2];
        if (key != 0)
        {
            for (var i = 3; i < copy.Length; i++)
                copy[i] ^= key;
        }

        if (copy[0] != 170)
            return false;
        var length = copy[4];
        if (length > 56)
            return false;
        var sum = 0;
        var end = 8 + length;
        for (var i = 4; i < end; i++)
            sum = (sum + copy[i]) & 255;
        if (copy[3] != sum)
            return false;
        data = copy[8..end];
        return true;
    }

    private static bool TryPayload(ReadOnlySpan<byte> report, byte reportId, int minPayload, out ReadOnlySpan<byte> payload)
    {
        if (report.Length >= minPayload && (reportId == 0 || report[0] != reportId))
        {
            payload = report;
            return true;
        }

        if (reportId != 0 && report.Length >= minPayload + 1 && report[0] == reportId)
        {
            payload = report[1..];
            return payload.Length >= minPayload;
        }

        payload = default;
        return false;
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
        if (!Arm(link, now, deadline, cancellationToken))
            return OfficialResult.None;
        OfficialResult? rejected = null;
        while (Budget(now, deadline) > 0 && !cancellationToken.IsCancellationRequested)
        {
            if (link.WaitRead(Budget(now, deadline), out var report) && report is { Length: > 0 })
            {
                var parsed = parse(report);
                if (parsed is { Status: OfficialReadStatus.Ok } ok)
                    return ok;
                if (parsed is { Status: OfficialReadStatus.OutOfRange } bad)
                    rejected = bad;
            }

            if (Budget(now, deadline) <= 0 || cancellationToken.IsCancellationRequested)
                break;
            link.ArmRead();
        }

        return rejected ?? OfficialResult.None;
    }

    private static bool Arm(IAtkReportLink link, Func<long> now, long deadline, CancellationToken cancellationToken)
    {
        while (Budget(now, deadline) > 0)
        {
            if (cancellationToken.IsCancellationRequested)
                return false;
            if (link.ArmRead())
                return true;
        }

        return false;
    }

    private static int Budget(Func<long> now, long deadline)
    {
        var remaining = deadline - now();
        if (remaining <= 0)
            return 0;
        return remaining > int.MaxValue ? int.MaxValue : (int)remaining;
    }
}

public static class RapooLink
{
    public static OfficialLinkKind ApplyName(OfficialLinkKind listed, string? productName)
    {
        if (string.IsNullOrEmpty(productName))
            return listed;
        if (productName.Contains("Receiver", StringComparison.OrdinalIgnoreCase)
            || productName.Contains("Dongle", StringComparison.OrdinalIgnoreCase))
            return OfficialLinkKind.Radio24;
        return listed;
    }
}
