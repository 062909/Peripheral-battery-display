using Xunit;

namespace PeripheralBattery.Core.Tests;

public class OfficialProtocolTests
{
    [Fact]
    public void Rapoo_multi_pid_odd_index_is_24g_and_a_single_pid_is_unmarked()
    {
        Assert.True(RapooDevices.TryFind(0x24AE, 17936, 0xFF00, 0x0002, null, out var wired));
        Assert.Equal(OfficialLinkKind.Wired, wired.ListedLink);
        Assert.True(RapooDevices.TryFind(0x24AE, 5136, 0xFF00, 0x0002, null, out var radio));
        Assert.Equal(OfficialLinkKind.Radio24, radio.ListedLink);
        Assert.Equal(RapooFamily.Nrf54, wired.Family);

        Assert.True(RapooDevices.TryFind(0x24AE, 17997, 0xFF00, 0x0002, null, out var single));
        Assert.Equal(OfficialLinkKind.Unknown, single.ListedLink);
        Assert.Equal(OfficialLinkKind.Radio24, RapooLink.ApplyName(OfficialLinkKind.Wired, "VT0 Receiver"));
        Assert.Equal(OfficialLinkKind.Wired, RapooLink.ApplyName(OfficialLinkKind.Wired, "VT0"));
    }

    [Fact]
    public void Rapoo_nrf_status_0_is_not_a_percent_and_a_wired_level_draws_the_bolt()
    {
        var wired = UserReport(7, status: 1, percent: 40);
        Assert.True(RapooOfficial.TryUserBytes(wired, 7, OfficialLinkKind.Wired, out var wiredLevel));
        Assert.Equal(40, wiredLevel.Percent);
        Assert.Equal(true, wiredLevel.Charging);

        var radio = UserReport(7, status: 1, percent: 40);
        Assert.True(RapooOfficial.TryUserBytes(radio, 7, OfficialLinkKind.Radio24, out var radioLevel));
        Assert.Equal(40, radioLevel.Percent);
        Assert.Equal(false, radioLevel.Charging);

        Assert.True(RapooOfficial.TryUserBytes(UserReport(7, status: 2, percent: 10), 7, OfficialLinkKind.Radio24, out var charging));
        Assert.Equal(true, charging.Charging);

        Assert.False(RapooOfficial.TryUserBytes(UserReport(7, status: 0, percent: 80), 7, OfficialLinkKind.Wired, out _));
        Assert.True(RapooOfficial.TryUserBytes(UserReport(7, status: 1, percent: 101), 7, OfficialLinkKind.Radio24, out var over));
        Assert.Equal(OfficialReadStatus.OutOfRange, over.Status);
        Assert.Null(over.Percent);
        Assert.Null(over.Charging);
    }

    [Fact]
    public void Telink_8373_is_24g_and_an_invalid_flag_is_not_a_percent()
    {
        Assert.True(RapooDevices.TryFind(0x24AE, 6367, 0xFF00, 0x000E, null, out var mouse));
        Assert.Equal(RapooFamily.Telink8373, mouse.Family);
        Assert.Equal(OfficialLinkKind.Radio24, mouse.ListedLink);

        var valid = Report(188, 0, 0, 0, 0, 1, 55, 0, 0);
        Assert.True(RapooOfficial.TryTelink8373(valid, OfficialLinkKind.Radio24, out var level));
        Assert.Equal(55, level.Percent);
        Assert.Equal(false, level.Charging);

        var charging = Report(188, 0, 0, 0, 0, 2, 55, 0, 0);
        Assert.True(RapooOfficial.TryTelink8373(charging, OfficialLinkKind.Radio24, out var on));
        Assert.Equal(true, on.Charging);

        Assert.False(RapooOfficial.TryTelink8373(Report(188, 0, 0, 0, 0, 0, 55, 0, 0), OfficialLinkKind.Radio24, out _));
        Assert.False(RapooOfficial.TryTelink8373(Report(188, 0xFF, 1, 0, 0, 1, 55, 0, 0), OfficialLinkKind.Radio24, out _));
        Assert.True(RapooOfficial.TryTelink8373(Report(188, 0, 0, 0, 0, 1, 130, 0, 0), OfficialLinkKind.Radio24, out var over));
        Assert.Null(over.Percent);
    }

    [Fact]
    public void Telink_8273_wired_publishes_an_invalid_flag_and_wireless_does_not()
    {
        Assert.True(RapooOfficial.TryTelink8273(Report(187, 0xB0, 0, 0, 0, 0, 40), OfficialLinkKind.Wired, out var wired));
        Assert.Equal(40, wired.Percent);
        Assert.Equal(true, wired.Charging);
        Assert.False(RapooOfficial.TryTelink8273(Report(187, 0xB0, 0, 0, 0, 0, 40), OfficialLinkKind.Radio24, out _));
        Assert.True(RapooOfficial.TryTelink8273(Report(187, 0xB0, 0, 0, 0, 1, 40), OfficialLinkKind.Radio24, out var radio));
        Assert.Equal(false, radio.Charging);
    }

    [Fact]
    public void Telink_keyboard_frames_stay_separate()
    {
        Assert.True(RapooDevices.TryFind(0x24AE, 18439, 0xFF00, 0x000E, null, out var v700));
        Assert.Equal(RapooFamily.TelinkV700, v700.Family);
        Assert.True(RapooDevices.TryFind(0x24AE, 18452, 0xFF00, 0x000E, null, out var a83));
        Assert.Equal(RapooFamily.TelinkA83, a83.Family);

        var v700Report = new byte[9];
        v700Report[0] = 186;
        v700Report[1] = 1;
        v700Report[7] = 1;
        v700Report[8] = 61;
        Assert.True(RapooOfficial.TryTelinkV700(v700Report, OfficialLinkKind.Radio24, out var level));
        Assert.Equal(61, level.Percent);
        Assert.Equal(false, level.Charging);

        var hidden = (byte[])v700Report.Clone();
        hidden[7] = 9;
        Assert.False(RapooOfficial.TryTelinkV700(hidden, OfficialLinkKind.Wired, out _));

        var a83Report = new byte[17];
        a83Report[0] = 186;
        a83Report[1] = 1;
        a83Report[9] = 70;
        a83Report[10] = 0x00;
        a83Report[11] = 0x80;
        Assert.True(RapooOfficial.TryTelinkA83(a83Report, OfficialLinkKind.Radio24, out var generic));
        Assert.Equal(70, generic.Percent);
        Assert.Equal(true, generic.Charging);
        Assert.False(RapooOfficial.TryTelinkA83(v700Report, OfficialLinkKind.Radio24, out _));
    }

    [Fact]
    public void Ch585_percent_is_the_byte_after_the_function_word()
    {
        var report = new byte[11];
        report[0] = 6;
        report[1] = 1;
        report[8] = 0x00;
        report[9] = 0x40;
        report[10] = 33;
        Assert.True(RapooOfficial.TryCh585(report, OfficialLinkKind.Unknown, out var level));
        Assert.Equal(33, level.Percent);
        Assert.Equal(false, level.Charging);
        Assert.Null(level.Charging == false ? null : level.Charging);
    }

    [Fact]
    public void Gcome_notice_does_not_treat_a_single_pid_as_wired()
    {
        Assert.True(RapooDevices.TryFind(0x24AE, 18482, 1, 0, null, out var vt68));
        Assert.Equal(OfficialLinkKind.Unknown, vt68.ListedLink);
        Assert.True(RapooOfficial.TryGcome([250, 251, 7, 0, 0, 44], out var idle));
        Assert.Equal(44, idle.Percent);
        Assert.NotEqual(true, idle.Charging);
        Assert.True(RapooOfficial.TryGcome([250, 251, 7, 0, 1, 44], out var charging));
        Assert.Equal(true, charging.Charging);
        Assert.True(RapooOfficial.TryGcome([250, 251, 7, 0, 4, 101], out var over));
        Assert.Null(over.Percent);
    }

    [Fact]
    public void Ap3228_query_uses_command_173_and_keeps_the_link()
    {
        var request = RapooOfficial.Ap3228Request();
        Assert.Equal(63, request.Length);
        Assert.Equal(173, request[2]);
        Assert.Equal(6, request[3]);
        var sum = 0;
        for (var i = 2; i < request.Length; i++)
            sum = (sum + request[i]) & 0xFFFF;
        Assert.Equal((byte)sum, request[0]);
        Assert.Equal((byte)(sum >> 8), request[1]);

        var reply = new byte[16];
        reply[0] = 4;
        reply[3] = 173;
        reply[4] = 2;
        reply[8] = 18;
        reply[9] = 1;
        Assert.True(RapooOfficial.TryAp3228(reply, OfficialLinkKind.Radio24, out var radio));
        Assert.Equal(18, radio.Percent);
        Assert.Equal(true, radio.Charging);

        reply[9] = 0;
        Assert.True(RapooOfficial.TryAp3228(reply, OfficialLinkKind.Wired, out var wired));
        Assert.Equal(true, wired.Charging);
        reply[8] = 140;
        Assert.True(RapooOfficial.TryAp3228(reply, OfficialLinkKind.Radio24, out var over));
        Assert.Null(over.Percent);
    }

    [Fact]
    public void Weisheng_373b_is_separate_from_the_evision_collection()
    {
        Assert.False(VgnOfficial.TryFind(0x320F, 0x5055, 0xFF1C, 0x0092, out _));
        Assert.False(VgnOfficial.TryFind(0x320F, 0x5088, 0xFF1C, 0x0092, out _));
        Assert.True(VgnOfficial.TryFind(0x373B, 0x1028, 0xFF1C, 0x0092, out var wired));
        Assert.Equal(OfficialLinkKind.Wired, wired.ListedLink);
        Assert.True(VgnOfficial.TryFind(0x373B, 0x1029, 0xFF1C, 0x0092, out var radio));
        Assert.Equal(OfficialLinkKind.Radio24, radio.ListedLink);

        Assert.True(VgnOfficial.TryWeisheng(Report(4, 0, 0, 26, 0, 0, 0, 0, 72), 4, OfficialLinkKind.Wired, out var level));
        Assert.Equal(72, level.Percent);
        Assert.Equal(true, level.Charging);
        Assert.True(VgnOfficial.TryWeisheng(Report(4, 0, 0, 26, 0, 0, 0, 0, 72), 4, OfficialLinkKind.Radio24, out var dongle));
        Assert.Equal(72, dongle.Percent);
        Assert.NotEqual(true, dongle.Charging);
        Assert.True(VgnOfficial.TryWeisheng(Report(4, 0, 0, 26, 0, 0, 0, 0, 150), 4, OfficialLinkKind.Wired, out var over));
        Assert.Null(over.Percent);
    }

    [Fact]
    public void Yongjiaxin_wired_reply_has_no_percent_and_the_other_reply_is_24g()
    {
        var request = VgnOfficial.YongjiaxinRequest();
        Assert.Equal(85, request[0]);
        Assert.Equal(48, request[1]);
        var wired = new byte[10];
        wired[1] = 48;
        wired[8] = 90;
        wired[9] = 1;
        Assert.True(VgnOfficial.TryYongjiaxin(wired, out var empty));
        Assert.Equal(OfficialReadStatus.Ok, empty.Status);
        Assert.Null(empty.Percent);
        Assert.Null(empty.Charging);

        var radio = new byte[10];
        radio[1] = 48;
        radio[8] = 90;
        radio[9] = 0;
        Assert.True(VgnOfficial.TryYongjiaxin(radio, out var level));
        Assert.Equal(90, level.Percent);
        Assert.NotEqual(true, level.Charging);
    }

    [Fact]
    public void Ld_ms_dongle_does_not_take_the_wired_bolt()
    {
        Assert.True(VgnOfficial.TryFind(0x391D, 6680, 0xFFA0, 0x0002, out var radio));
        Assert.Equal(OfficialLinkKind.Radio24, radio.ListedLink);
        Assert.True(VgnOfficial.TryFind(0x391D, 4123, 0xFFA0, 0x0002, out var wired));
        Assert.Equal(OfficialLinkKind.Wired, wired.ListedLink);
        var request = VgnOfficial.LdMsRequest();
        Assert.Equal(32, request.Length);
        Assert.Equal(2, request[0]);
        Assert.Equal(37, request[1]);
        Assert.Equal(0, request[2]);
        Assert.True(VgnOfficial.TryLdMs(Report(160, 2, 37, 15), 160, OfficialLinkKind.Radio24, out var dongle));
        Assert.Equal(15, dongle.Percent);
        Assert.NotEqual(true, dongle.Charging);
        Assert.True(VgnOfficial.TryLdMs(Report(160, 2, 37, 15), 160, OfficialLinkKind.Wired, out var line));
        Assert.Equal(true, line.Charging);
    }

    [Fact]
    public void Y2_battery_follows_the_online_byte_and_does_not_invent_a_link()
    {
        Assert.Equal(new byte[] { 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 73 }, VgnOfficial.Y2Command(4));
        Assert.Equal(new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 74 }, VgnOfficial.Y2Command(3));

        var idle = new byte[8];
        idle[0] = 8;
        idle[1] = 4;
        idle[6] = 20;
        Assert.True(VgnOfficial.TryY2(idle, 8, 4, OfficialLinkKind.Unknown, out var unmarked));
        Assert.Equal(20, unmarked.Percent);
        Assert.Equal(false, unmarked.Charging);

        var radio = (byte[])idle.Clone();
        radio[7] = 1;
        Assert.True(VgnOfficial.TryY2(radio, 8, 4, OfficialLinkKind.Radio24, out var dongle));
        Assert.Equal(true, dongle.Charging);
        Assert.True(VgnOfficial.TryY2(idle, 8, 4, OfficialLinkKind.Wired, out var line));
        Assert.Equal(true, line.Charging);
    }

    [Fact]
    public void Beiying_does_not_turn_a_missing_feature_byte_into_zero_or_one_hundred()
    {
        Assert.False(VgnOfficial.TryBeiyingWired([9, 135, 0, 0, 1, 0, 2, 0], out _));
        var feature = new byte[9];
        feature[0] = 9;
        feature[8] = 0;
        Assert.True(VgnOfficial.TryBeiyingWired(feature, out var zero));
        Assert.Equal(0, zero.Percent);
        Assert.Equal(true, zero.Charging);
        feature[8] = 101;
        Assert.True(VgnOfficial.TryBeiyingWired(feature, out var over));
        Assert.Null(over.Percent);

        Assert.True(VgnOfficial.TryFind(0x3554, 64009, 0xFF02, 0x0002, out var dongle));
        Assert.Equal(OfficialLinkKind.Radio24, dongle.ListedLink);
        Assert.True(VgnOfficial.TryBeiyingDongle(Report(19, 74, 0, 0, 0, 63), 19, out var level));
        Assert.Equal(63, level.Percent);
        Assert.NotEqual(true, level.Charging);
    }

    [Fact]
    public void Mchose_0900_uses_slice_7_and_does_not_replace_zero_or_clamp()
    {
        var command = MchoseOfficial.InfoCommand();
        Assert.Equal(0x4D, command[0]);
        Assert.Equal(1, command[1]);
        Assert.Equal(0x00, command[4]);
        Assert.Equal(0x09, command[5]);
        Assert.Equal(0x08, command[8]);
        Assert.True(MchoseOfficial.Matches(0x3837, 4116, 0xFF01));
        Assert.Equal(OfficialLinkKind.Radio24, MchoseOfficial.Link(4116));
        Assert.Equal(OfficialLinkKind.Wired, MchoseOfficial.Link(16426));
        Assert.False(MchoseOfficial.Matches(0x3837, 16450, 0xFF01));

        var report = new byte[21];
        report[0] = 0x4D;
        report[4] = 0x00;
        report[5] = 0x09;
        report[19] = 0;
        report[20] = 0;
        Assert.True(MchoseOfficial.TryInfo(report, OfficialLinkKind.Wired, out var zero));
        Assert.Equal(0, zero.Percent);
        Assert.Equal(true, zero.Charging);
        report[20] = 101;
        Assert.True(MchoseOfficial.TryInfo(report, OfficialLinkKind.Radio24, out var over));
        Assert.Null(over.Percent);
        report[19] = 1;
        report[20] = 50;
        Assert.True(MchoseOfficial.TryInfo(report, OfficialLinkKind.Radio24, out var radio));
        Assert.Equal(50, radio.Percent);
        Assert.Equal(true, radio.Charging);
        report[19] = 0;
        Assert.True(MchoseOfficial.TryInfo(report, OfficialLinkKind.Radio24, out var idle));
        Assert.Equal(false, idle.Charging);
    }

    [Fact]
    public void Mchose_0600_zero_is_a_disconnect_and_not_a_percent()
    {
        var report = new byte[20];
        report[3] = 0x00;
        report[4] = 0x06;
        report[7] = 0x02;
        report[10] = 0;
        Assert.False(MchoseOfficial.TryPush(report, OfficialLinkKind.Radio24, out _));
        report[10] = 22;
        report[8] = 0x02;
        report[19] = 1;
        Assert.True(MchoseOfficial.TryPush(report, OfficialLinkKind.Radio24, out var level));
        Assert.Equal(22, level.Percent);
        Assert.Equal(true, level.Charging);
    }

    [Fact]
    public void Eweadn_hfd87_work_mode_selects_the_bolt_and_other_names_do_not_match()
    {
        Assert.True(EweadnHfd.Matches(0x0C45, 0x8006, 0xFF60, 0x0061, "X87"));
        Assert.False(EweadnHfd.Matches(0x0C45, 0x8006, 0x0001, 0x0006, "X87"));
        Assert.False(EweadnHfd.Matches(0x0C45, 0x8006, 0xFF60, 0x0061, "Some Other Keyboard"));
        Assert.False(EweadnHfd.Matches(0x0C45, 0x80BB, 0xFF60, 0x0061, "X87 V2"));
        Assert.True(EweadnHfd.Matches(0x0C45, 0xFEFE, 0xFF60, 0x0061, "2.4G Dongle"));
        Assert.False(EweadnHfd.Matches(0x05AC, 0x024F, 0xFF60, 0x0061, "Apple Internal Keyboard"));

        var data = new byte[64];
        data[16] = 0;
        data[17] = 48;
        data[18] = 0;
        Assert.True(EweadnHfd.TryParseAssembled(data, out var usb));
        Assert.Equal(48, usb.Percent);
        Assert.Equal(true, usb.Charging);

        data[16] = 3;
        Assert.True(EweadnHfd.TryParseAssembled(data, out var radio));
        Assert.Equal(false, radio.Charging);
        data[18] = 1;
        Assert.True(EweadnHfd.TryParseAssembled(data, out var charging));
        Assert.Equal(true, charging.Charging);
        data[18] = 2;
        Assert.True(EweadnHfd.TryParseAssembled(data, out var full));
        Assert.Equal(false, full.Charging);
        data[16] = 1;
        data[18] = 0;
        Assert.True(EweadnHfd.TryParseAssembled(data, out var bluetooth));
        Assert.Equal(false, bluetooth.Charging);
        data[17] = 140;
        Assert.True(EweadnHfd.TryParseAssembled(data, out var over));
        Assert.Null(over.Percent);

        Assert.True(EweadnHfd.TryParseNotify([85, 251, 2, 0, 12], out var notify));
        Assert.Equal(12, notify.Percent);
        Assert.Equal(false, notify.Charging);
    }

    [Fact]
    public void A_published_unknown_percent_does_not_draw_a_bolt()
    {
        var device = Assert.Single(DeviceAggregator.Combine(
        [
            new RawDeviceReading
            {
                SourceId = "vgn-yongjiaxin",
                Priority = SourcePriority.Vendor,
                InstanceId = "vgn-yongjiaxin:391D:1A01",
                BatteryPercent = null,
                Charging = true,
            },
        ], EmptyOverrideStore.Instance));
        Assert.Null(device.BatteryPercent);
        Assert.False(DeviceListComposition.Describe(device).Bolt);
    }

    private static byte[] UserReport(byte reportId, int status, int percent)
    {
        var report = new byte[9];
        report[0] = reportId;
        report[7] = (byte)status;
        report[8] = (byte)percent;
        return report;
    }

    private static byte[] Report(byte reportId, params byte[] payload)
    {
        var report = new byte[payload.Length + 1];
        report[0] = reportId;
        payload.CopyTo(report, 1);
        return report;
    }
}
