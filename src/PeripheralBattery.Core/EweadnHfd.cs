namespace PeripheralBattery.Core;

/// <summary>
/// 前行者 HFD87 battery from the public app
/// (<c>https://hub.eweadn.cn/</c>, <c>hfd87-app.js</c>, <c>deviceJson/hfd.json</c>
/// rows whose page is <c>hfd87/web</c>).
/// <c>GET_DEVICE_INFO</c> is 160. Output starts with <c>0xAA</c>.
/// Input must start with <c>0x55</c>. Payload bytes after the 8-byte header
/// are concatenated, then <c>workMode</c> is byte 16, <c>battery</c> byte 17,
/// and <c>chargeStatus</c> byte 18.
/// Work mode 0 is USB, 1 is Bluetooth, anything else is 2.4G.
/// Charge 1 is charging. Charge 2 is full and is not the charging bolt by itself.
/// hfd68 and hfd87v2 are different pages and are not read with this frame.
/// This is not the ATK HFD reader.
/// </summary>
public static class EweadnHfd
{
    public const byte OutputHeader = 0xAA;
    public const byte InputHeader = 0x55;
    public const byte GetDeviceInfo = 160;
    public const int ContentSize = 64;
    public const int HeaderSize = 8;
    public const int TimeoutMs = 800;
    public const string SourceId = "eweadn-hfd87";

    private readonly record struct Row(int VendorId, int ProductId, string ProductName, ushort? UsagePage, ushort Usage);

    public static bool Matches(int vendorId, int productId, int usagePage, int usage, string? productName)
    {
        if (string.IsNullOrWhiteSpace(productName))
            return false;
        var name = productName.Trim();
        foreach (var row in Rows)
        {
            if (row.VendorId != vendorId || row.ProductId != productId)
                continue;
            if (!name.Equals(row.ProductName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (row.UsagePage is ushort page)
            {
                if (usagePage != page || usage != row.Usage)
                    continue;
            }
            else if (usagePage < 0xFF00)
            {
                continue;
            }

            return true;
        }

        return false;
    }

    public static OfficialResult Read(
        IAtkReportLink link,
        int inputReportByteLength,
        int outputReportByteLength,
        CancellationToken cancellationToken,
        Func<long>? nowMs = null,
        int timeoutMs = TimeoutMs)
    {
        if (outputReportByteLength <= HeaderSize || inputReportByteLength <= 0)
            return OfficialResult.FailedToSend;
        var chunk = outputReportByteLength - HeaderSize;
        var assembled = new List<byte>(ContentSize);
        var address = 0;
        while (assembled.Count < ContentSize)
        {
            var take = Math.Min(chunk, ContentSize - address);
            var packet = new byte[outputReportByteLength];
            packet[0] = OutputHeader;
            packet[1] = GetDeviceInfo;
            packet[2] = (byte)take;
            packet[3] = (byte)address;
            packet[4] = (byte)(address >> 8);
            var phase = AtkOfficialExchange.Send(
                link,
                inputReportByteLength,
                outputReportByteLength,
                0,
                packet,
                static report => report.Length > HeaderSize && report[0] == InputHeader && report[1] == GetDeviceInfo,
                cancellationToken,
                nowMs,
                timeoutMs,
                out var report);
            if (phase == AtkExchangePhase.SendFailed)
                return OfficialResult.FailedToSend;
            if (phase != AtkExchangePhase.Accepted || report is null || report.Length <= HeaderSize)
                return OfficialResult.None;
            var body = report.AsSpan(HeaderSize);
            var copy = Math.Min(take, body.Length);
            if (copy < take)
                return OfficialResult.None;
            assembled.AddRange(body[..copy].ToArray());
            address += take;
        }

        return TryParseAssembled(assembled.ToArray(), out var result) ? result : OfficialResult.None;
    }

    public static bool TryParseAssembled(ReadOnlySpan<byte> data, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (data.Length < 19)
            return false;
        var link = data[16] switch
        {
            0 => OfficialLinkKind.Wired,
            1 => OfficialLinkKind.Bluetooth,
            _ => OfficialLinkKind.Radio24,
        };
        var charging = data[18] == 1;
        result = OfficialResult.Present(data[17], charging, link);
        return true;
    }

    /// <summary>
    /// Notify <c>85, 251, 2</c>: charge at byte 3, battery at byte 4.
    /// The link is not in this notice, so it stays unmarked.
    /// </summary>
    public static bool TryParseNotify(ReadOnlySpan<byte> report, out OfficialResult result)
    {
        result = OfficialResult.None;
        if (report.Length < 5 || report[0] != 85 || report[1] != 251 || report[2] != 2)
            return false;
        result = OfficialResult.Present(report[4], report[3] == 1, OfficialLinkKind.Unknown);
        return true;
    }

    private static readonly Row[] Rows =
    [
        new(0x0C45, 0xFEFE, "2.4G Dongle", 0xFF60, 0x0061),
        new(0x0C45, 0x8009, "USB KEYBOARD", null, 0),
        new(0x0C45, 0x8009, "X75 Pro", null, 0),
        new(0x0C45, 0x8006, "X75 Pro", null, 0),
        new(0x05AC, 0x024F, "DEEP80", null, 0),
        new(0x05AC, 0x024F, "2.4G Wireless Receiver", null, 0),
        new(0x0C45, 0x8006, "X87", null, 0),
        new(0x0C45, 0x8006, "MUSE-M98", null, 0),
        new(0x0C45, 0x8802, "MUSE-M98", null, 0),
        new(0x0C45, 0x2711, "MUSE-M98", null, 0),
        new(0x0C45, 0xFEFE, "MUSE-M98", null, 0),
        new(0x0C45, 0x8006, "SMART875", null, 0),
        new(0x0C45, 0xFEFE, "SMART875", null, 0),
        new(0x0C45, 0x8801, "DK108", null, 0),
    ];
}
