using System.Runtime.InteropServices;
using System.Text;

namespace ATC.Core.Discovery;

public sealed class HidDeviceInfo
{
    public int VendorId { get; init; }
    public int ProductId { get; init; }
    public int UsagePage { get; init; }
    public int Usage { get; init; }
    public int InputReportLength { get; init; }
    public int OutputReportLength { get; init; }
    public int FeatureReportLength { get; init; }
    public int VersionNumber { get; init; }
    public int? InterfaceNumber { get; init; }
    public string DevicePath { get; init; } = string.Empty;
    public string SerialNumber { get; init; } = string.Empty;
    public string ProductString { get; init; } = string.Empty;
    public string ManufacturerString { get; init; } = string.Empty;
}

/// <summary>
/// Pure Win32 SetupAPI + HID.dll enumerator (zero third-party native dependencies).
/// </summary>
public static class Win32HidEnumerator
{
    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HiddAttributes
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(IntPtr hidDeviceObject, ref HiddAttributes attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(IntPtr hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetSerialNumberString(IntPtr hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetProductString(IntPtr hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetManufacturerString(IntPtr hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize,
        out int requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static List<HidDeviceInfo> Enumerate()
    {
        var results = new List<HidDeviceInfo>();
        HidD_GetHidGuid(out var hidGuid);

        var devInfoSet = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfoSet == InvalidHandleValue || devInfoSet == IntPtr.Zero)
        {
            return results;
        }

        try
        {
            uint index = 0;
            var ifaceData = new SpDeviceInterfaceData { cbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            while (SetupDiEnumDeviceInterfaces(devInfoSet, IntPtr.Zero, ref hidGuid, index, ref ifaceData))
            {
                index++;
                SetupDiGetDeviceInterfaceDetail(devInfoSet, ref ifaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
                if (requiredSize <= 0)
                {
                    continue;
                }

                var detailBuf = Marshal.AllocHGlobal(requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devInfoSet, ref ifaceData, detailBuf, requiredSize, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    var pathPtr = IntPtr.Add(detailBuf, 4);
                    var devicePath = Marshal.PtrToStringUni(pathPtr);
                    if (string.IsNullOrWhiteSpace(devicePath))
                    {
                        continue;
                    }

                    var item = InspectDevicePath(devicePath);
                    if (item is not null)
                    {
                        results.Add(item);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }

        return results;
    }

    private static HidDeviceInfo? InspectDevicePath(string devicePath)
    {
        var handle = CreateFile(devicePath, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == InvalidHandleValue || handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var attrs = new HiddAttributes { Size = Marshal.SizeOf<HiddAttributes>() };
            if (!HidD_GetAttributes(handle, ref attrs))
            {
                return null;
            }

            int usagePage = 0;
            int usage = 0;
            int inputLen = 0;
            int outputLen = 0;
            int featureLen = 0;
            if (HidD_GetPreparsedData(handle, out var preparsed) && preparsed != IntPtr.Zero)
            {
                try
                {
                    if (HidP_GetCaps(preparsed, out var caps) >= 0)
                    {
                        usagePage = caps.UsagePage;
                        usage = caps.Usage;
                        inputLen = caps.InputReportByteLength;
                        outputLen = caps.OutputReportByteLength;
                        featureLen = caps.FeatureReportByteLength;
                    }
                }
                finally
                {
                    HidD_FreePreparsedData(preparsed);
                }
            }

            var snBuf = new StringBuilder(256);
            var prodBuf = new StringBuilder(256);
            var mfgBuf = new StringBuilder(256);
            var sn = HidD_GetSerialNumberString(handle, snBuf, snBuf.Capacity * 2) ? snBuf.ToString().Trim() : string.Empty;
            var prod = HidD_GetProductString(handle, prodBuf, prodBuf.Capacity * 2) ? prodBuf.ToString().Trim() : string.Empty;
            var mfg = HidD_GetManufacturerString(handle, mfgBuf, mfgBuf.Capacity * 2) ? mfgBuf.ToString().Trim() : string.Empty;

            return new HidDeviceInfo
            {
                VendorId = attrs.VendorID,
                ProductId = attrs.ProductID,
                UsagePage = usagePage,
                Usage = usage,
                InputReportLength = inputLen,
                OutputReportLength = outputLen,
                FeatureReportLength = featureLen,
                VersionNumber = attrs.VersionNumber,
                InterfaceNumber = ParseInterfaceNumber(devicePath),
                DevicePath = devicePath,
                SerialNumber = sn,
                ProductString = prod,
                ManufacturerString = mfg,
            };
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static int? ParseInterfaceNumber(string path)
    {
        var idx = path.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0 && idx + 6 <= path.Length)
        {
            var hex = path.Substring(idx + 4, 2);
            if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var num))
            {
                return num;
            }
        }
        return null;
    }
}
