namespace PeripheralBattery.Core;

/// <summary>
/// How an official hub classifies the link. <see cref="Unknown"/> is not
/// treated as wired: the charging bolt then stays on the official field.
/// </summary>
public enum OfficialLinkKind
{
    Unknown = 0,
    Wired = 1,
    Radio24 = 2,
    Bluetooth = 3,
}

public enum OfficialReadStatus
{
    NoReply = 0,
    SendFailed = 1,
    OutOfRange = 2,
    Ok = 3,
}

/// <summary>
/// A battery the official parser actually produced. A value outside 0–100
/// stays unknown. A wired link with a shown level is charging even when the
/// official field is not. 2.4G, Bluetooth, and an unmarked link stay on that field.
/// </summary>
public readonly record struct OfficialResult(OfficialReadStatus Status, int? Percent, bool? Charging)
{
    public static OfficialResult None => new(OfficialReadStatus.NoReply, null, null);

    public static OfficialResult FailedToSend => new(OfficialReadStatus.SendFailed, null, null);

    public static OfficialResult Present(int rawPercent, bool? officialCharging, OfficialLinkKind link)
    {
        if (rawPercent is < 0 or > 100)
            return new(OfficialReadStatus.OutOfRange, null, null);
        return new(OfficialReadStatus.Ok, rawPercent, WiredCharging.Apply(officialCharging, AsWired(link), rawPercent));
    }

    public static bool? AsWired(OfficialLinkKind link) => link switch
    {
        OfficialLinkKind.Wired => true,
        OfficialLinkKind.Radio24 => false,
        _ => null,
    };
}

public static class OfficialNotes
{
    public const string InterfaceBusy = "接口被占用。请先退出官方驱动，再点刷新。";
    public const string SendFailed = "查询没有发出去。";
    public const string NoReply = "没有收到电量报告。";
    public const string LevelOutOfRange = "电量不在 0–100。";

    public static string? For(OfficialReadStatus status) => status switch
    {
        OfficialReadStatus.Ok => null,
        OfficialReadStatus.SendFailed => SendFailed,
        OfficialReadStatus.OutOfRange => LevelOutOfRange,
        _ => NoReply,
    };
}

/// <summary>
/// Feature reports used by a few official hubs. The buffer's first byte is
/// the report id, matching <c>HidD_SetFeature</c> and WebHID
/// <c>receiveFeatureReport</c>.
/// </summary>
public interface IOfficialFeatureLink
{
    bool SetFeature(byte reportId, ReadOnlySpan<byte> payload, int featureLength);

    bool GetFeature(byte reportId, int featureLength, out byte[]? report);
}
