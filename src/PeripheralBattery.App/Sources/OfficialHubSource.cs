using System.Runtime.InteropServices;
using System.Text;
using PeripheralBattery.Core;
using PeripheralBattery.Native;

namespace PeripheralBattery.Sources;

/// <summary>
/// Official web-hub battery readers for Rapoo, VGN, MCHOSE, and EWEADN HFD87.
/// Each family keeps its own frame. The HID product string stays the display name.
/// </summary>
internal sealed class OfficialHubSource : IVendorBatterySource
{
    public string SourceId => "official-hub";

    public int Priority => SourcePriority.Vendor;

    public Task<IReadOnlyList<RawDeviceReading>> ReadAsync(CancellationToken cancellationToken)
    {
        return Task.Run(() => (IReadOnlyList<RawDeviceReading>)Read(cancellationToken), cancellationToken);
    }

    private static List<RawDeviceReading> Read(CancellationToken cancellationToken)
    {
        var readings = new List<RawDeviceReading>();
        var busy = false;
        NativeMethods.HidD_GetHidGuid(out var guid);
        var set = NativeMethods.SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, NativeMethods.DigcfPresent | NativeMethods.DigcfDeviceInterface);
        if (set == IntPtr.Zero || set == NativeMethods.InvalidHandle)
            return readings;

        try
        {
            for (var index = 0; ; index++)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;
                var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!NativeMethods.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref data))
                    break;
                var path = ReadPath(set, ref data);
                if (path is null)
                    continue;
                var ids = DeviceIdentity.ParseVidPid(path);
                if (ids.VendorId is not int vid || ids.ProductId is not int pid || !AcceptsVendor(vid))
                    continue;
                try
                {
                    if (Probe(path, vid, pid, cancellationToken, out var failed) is RawDeviceReading reading)
                        readings.Add(reading);
                    else if (failed)
                        busy = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }
        }
        finally
        {
            NativeMethods.SetupDiDestroyDeviceInfoList(set);
        }

        var kept = Prefer(readings);
        if (kept.Count == 0 && busy)
            kept.Add(Busy());
        return kept;
    }

    private static RawDeviceReading? Probe(
        string path,
        int vendorId,
        int productId,
        CancellationToken cancellationToken,
        out bool openFailed)
    {
        openFailed = false;
        var looked = Open(path, exclusive: false);
        if (!Usable(looked))
            return null;

        string? name;
        HidCaps caps;
        string? id;
        try
        {
            if (!Describe(looked, vendorId, productId, out name, out caps, out id))
                return null;
        }
        finally
        {
            NativeMethods.CloseHandle(looked);
        }

        var handle = Open(path, exclusive: true);
        if (!Usable(handle))
            handle = Open(path, exclusive: false);
        if (!Usable(handle))
        {
            openFailed = true;
            return null;
        }

        try
        {
            if (!Describe(handle, vendorId, productId, out name, out caps, out id) || id is null)
                return null;
            using var io = new OfficialIo(handle, caps.InputReportByteLength, cancellationToken);
            var result = Dispatch(io, caps, vendorId, productId, name, cancellationToken);
            var percent = result.Status == OfficialReadStatus.Ok ? result.Percent : null;
            var charging = result.Status == OfficialReadStatus.Ok ? result.Charging : null;
            return new RawDeviceReading
            {
                SourceId = id,
                Priority = SourcePriority.Vendor,
                InstanceId = id + ":" + vendorId.ToString("X4") + ":" + productId.ToString("X4"),
                WindowsName = name,
                VendorId = vendorId,
                ProductId = productId,
                KindHint = Kind(vendorId, productId, caps.UsagePage, caps.Usage, name),
                BatteryPercent = percent,
                Charging = charging,
                Note = OfficialNotes.For(result.Status),
            };
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private static OfficialResult Dispatch(
        OfficialIo io,
        HidCaps caps,
        int vendorId,
        int productId,
        string? name,
        CancellationToken cancellationToken)
    {
        if (RapooDevices.TryFind(vendorId, productId, caps.UsagePage, caps.Usage, name, out var rapoo))
            return RapooOfficial.Read(io, caps.InputReportByteLength, caps.OutputReportByteLength, rapoo, cancellationToken);
        if (VgnOfficial.TryFind(vendorId, productId, caps.UsagePage, caps.Usage, out var vgn))
            return VgnOfficial.Read(io, io, caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength, vgn, cancellationToken);
        if (MchoseOfficial.Matches(vendorId, productId, caps.UsagePage))
            return MchoseOfficial.Read(io, caps.InputReportByteLength, caps.OutputReportByteLength, productId, cancellationToken);
        if (EweadnHfd.Matches(vendorId, productId, caps.UsagePage, caps.Usage, name))
            return EweadnHfd.Read(io, caps.InputReportByteLength, caps.OutputReportByteLength, cancellationToken);
        return OfficialResult.None;
    }

    private static DeviceKind Kind(int vendorId, int productId, int usagePage, int usage, string? name)
    {
        if (RapooDevices.TryFind(vendorId, productId, usagePage, usage, name, out var rapoo))
            return rapoo.Kind;
        if (VgnOfficial.TryFind(vendorId, productId, usagePage, usage, out var vgn))
            return vgn.Kind;
        if (MchoseOfficial.Matches(vendorId, productId, usagePage))
            return DeviceKind.Mouse;
        if (EweadnHfd.Matches(vendorId, productId, usagePage, usage, name))
            return DeviceKind.Keyboard;
        return DeviceKind.Unknown;
    }

    private static bool Describe(IntPtr handle, int vendorId, int productId, out string? name, out HidCaps caps, out string? id)
    {
        name = null;
        caps = default;
        id = null;
        var attributes = new HidAttributes { Size = Marshal.SizeOf<HidAttributes>() };
        if (!NativeMethods.HidD_GetAttributes(handle, ref attributes))
            return false;
        if (attributes.VendorId != vendorId || attributes.ProductId != productId)
            return false;
        if (!NativeMethods.HidD_GetPreparsedData(handle, out var preparsed) || preparsed == IntPtr.Zero)
            return false;
        try
        {
            if (NativeMethods.HidP_GetCaps(preparsed, ref caps) != NativeMethods.HidPStatusSuccess)
                return false;
            name = ReadProduct(handle);
            if (RapooDevices.TryFind(vendorId, productId, caps.UsagePage, caps.Usage, name, out var rapoo))
                id = RapooOfficial.SourceId(rapoo.Family);
            else if (VgnOfficial.TryFind(vendorId, productId, caps.UsagePage, caps.Usage, out var vgn))
                id = VgnOfficial.SourceId(vgn.Family);
            else if (MchoseOfficial.Matches(vendorId, productId, caps.UsagePage))
                id = MchoseOfficial.SourceId;
            else if (EweadnHfd.Matches(vendorId, productId, caps.UsagePage, caps.Usage, name))
                id = EweadnHfd.SourceId;
            return id is not null;
        }
        finally
        {
            NativeMethods.HidD_FreePreparsedData(preparsed);
        }
    }

    private static List<RawDeviceReading> Prefer(List<RawDeviceReading> readings)
    {
        var best = new Dictionary<string, RawDeviceReading>(StringComparer.OrdinalIgnoreCase);
        foreach (var reading in readings)
        {
            var key = reading.InstanceId ?? "";
            if (!best.TryGetValue(key, out var current) || Better(reading, current))
                best[key] = reading;
        }

        return best.Values.ToList();
    }

    private static bool Better(RawDeviceReading candidate, RawDeviceReading current) =>
        candidate.BatteryPercent is not null && current.BatteryPercent is null;

    private static RawDeviceReading Busy() => new()
    {
        SourceId = "official-hub",
        Priority = SourcePriority.Vendor,
        InstanceId = "official-hub:busy",
        Note = OfficialNotes.InterfaceBusy,
    };

    private static bool AcceptsVendor(int vendorId) => vendorId is 0x24AE or 0x3837 or 0x373B or 0x391D or 0x3554 or 0x258A or 0x0C45 or 0x05AC;

    private static IntPtr Open(string path, bool exclusive)
    {
        var share = exclusive
            ? 0u
            : NativeMethods.FileShareRead | NativeMethods.FileShareWrite | NativeMethods.FileShareDelete;
        var access = NativeMethods.GenericRead | NativeMethods.GenericWrite;
        return NativeMethods.CreateFile(path, access, share, IntPtr.Zero, NativeMethods.OpenExisting, NativeMethods.FileFlagOverlapped, IntPtr.Zero);
    }

    private static bool Usable(IntPtr handle) =>
        handle != IntPtr.Zero && handle != NativeMethods.InvalidHandle;

    private static string? ReadPath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data)
    {
        NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var required, IntPtr.Zero);
        if (required < 8)
            return null;
        var buffer = Marshal.AllocHGlobal(required);
        try
        {
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
            if (!NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, required, out _, IntPtr.Zero))
                return null;
            var path = Marshal.PtrToStringUni(IntPtr.Add(buffer, 4));
            if (string.IsNullOrWhiteSpace(path))
                path = Marshal.PtrToStringUni(IntPtr.Add(buffer, 8));
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? ReadProduct(IntPtr handle)
    {
        var bytes = new byte[512];
        if (!NativeMethods.HidD_GetProductString(handle, bytes, bytes.Length))
            return null;
        var text = Encoding.Unicode.GetString(bytes);
        var end = text.IndexOf('\0');
        if (end >= 0)
            text = text[..end];
        text = text.Trim();
        return DeviceIdentity.IsMeaningfulName(text) ? text : null;
    }

    private sealed class OfficialIo : IAtkReportLink, IOfficialFeatureLink, IDisposable
    {
        private readonly IntPtr _handle;
        private readonly AkkoHuaxiLink _link;

        public OfficialIo(IntPtr handle, int inputReportByteLength, CancellationToken cancellationToken)
        {
            _handle = handle;
            _link = new AkkoHuaxiLink(handle, inputReportByteLength, cancellationToken);
        }

        public void FlushInput() => _link.FlushInput();

        public bool ArmRead() => _link.ArmRead();

        public bool SendOutput(ReadOnlySpan<byte> report, int timeoutMs) => _link.SendOutput(report, timeoutMs);

        public bool WaitRead(int timeoutMs, out byte[]? report) => _link.WaitRead(timeoutMs, out report);

        public bool SetFeature(byte reportId, ReadOnlySpan<byte> payload, int featureLength)
        {
            if (featureLength < 1 + payload.Length || featureLength > 4096)
                return false;
            var buffer = new byte[featureLength];
            buffer[0] = reportId;
            payload.CopyTo(buffer.AsSpan(1));
            return NativeMethods.HidD_SetFeature(_handle, buffer, buffer.Length);
        }

        public bool GetFeature(byte reportId, int featureLength, out byte[]? report)
        {
            report = null;
            if (featureLength < 2 || featureLength > 4096)
                return false;
            var buffer = new byte[featureLength];
            buffer[0] = reportId;
            if (!NativeMethods.HidD_GetFeature(_handle, buffer, buffer.Length))
                return false;
            report = buffer;
            return true;
        }

        public void Dispose() => _link.Dispose();
    }
}
