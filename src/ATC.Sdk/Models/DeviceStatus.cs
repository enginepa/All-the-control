using System.Text.Json.Serialization;

namespace ATC.Sdk.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DeviceStatus
{
    Online,
    Standby,
    Offline,
    Disconnected,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TransportKind
{
    Wired,
    UsbHid,
    Dongle24G,
    BluetoothHid,
    Ble,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TransportPreference
{
    Auto,
    Wired,
    UsbHid,
    Dongle24G,
    BluetoothHid,
    Ble,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ArchKind
{
    X64,
    X86,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunMode
{
    Persistent,
    OnDemand,
}

public enum ColorFormat
{
    Raw = 0,
    Rgb888 = 1,
    Rgba8888 = 2,
}

public static class TransportExtensions
{
    public static int GetPriority(this TransportKind kind) => kind switch
    {
        TransportKind.Wired => 50,
        TransportKind.UsbHid => 40,
        TransportKind.Dongle24G => 30,
        TransportKind.BluetoothHid => 20,
        TransportKind.Ble => 10,
        _ => 0,
    };

    public static TransportKind ParseTransport(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return TransportKind.UsbHid;
        }
        return raw.Trim().ToLowerInvariant() switch
        {
            "wired" => TransportKind.Wired,
            "usb_hid" or "usbhid" => TransportKind.UsbHid,
            "dongle_24g" or "dongle24g" or "2.4g" => TransportKind.Dongle24G,
            "bluetooth_hid" or "bluetoothhid" => TransportKind.BluetoothHid,
            "ble" => TransportKind.Ble,
            _ => Enum.TryParse<TransportKind>(raw, ignoreCase: true, out var parsed) ? parsed : TransportKind.UsbHid,
        };
    }

    public static string ToProtocolString(this TransportKind kind) => kind switch
    {
        TransportKind.Wired => "wired",
        TransportKind.UsbHid => "usb_hid",
        TransportKind.Dongle24G => "dongle_24g",
        TransportKind.BluetoothHid => "bluetooth_hid",
        TransportKind.Ble => "ble",
        _ => "usb_hid",
    };
}
