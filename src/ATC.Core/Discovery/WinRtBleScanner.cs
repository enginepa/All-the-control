using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth.Advertisement;

namespace ATC.Core.Discovery;

public sealed class BleAdvertisementEntry
{
    public ulong BluetoothAddress { get; init; }
    public string FormattedAddress { get; init; } = string.Empty;
    public string LocalName { get; set; } = string.Empty;
    public List<string> ServiceUuids { get; set; } = [];
    public Dictionary<int, byte[]> ManufacturerData { get; set; } = new();
    public short Rssi { get; set; }
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// WinRT BluetoothLEAdvertisementWatcher wrapper maintaining an in-memory cache of nearby BLE peripherals.
/// Fails gracefully if the host has no Bluetooth radio or Bluetooth is turned off.
/// </summary>
public sealed class WinRtBleScanner : IDisposable
{
    private readonly ConcurrentDictionary<ulong, BleAdvertisementEntry> _cache = new();
    private BluetoothLEAdvertisementWatcher? _watcher;
    private bool _started;

    public bool IsRunning => _started;
    public string? LastError { get; private set; }

    public void Start()
    {
        if (_started)
        {
            return;
        }
        try
        {
            _watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active,
            };
            _watcher.Received += OnAdvertisementReceived;
            _watcher.Stopped += OnWatcherStopped;
            _watcher.Start();
            _started = true;
            LastError = null;
        }
        catch (Exception ex)
        {
            _started = false;
            LastError = ex.Message;
        }
    }

    public List<BleAdvertisementEntry> GetActiveEntries(TimeSpan maxAge)
    {
        var cutoff = DateTimeOffset.UtcNow - maxAge;
        var list = new List<BleAdvertisementEntry>();
        foreach (var kv in _cache)
        {
            if (kv.Value.LastSeenUtc >= cutoff)
            {
                list.Add(kv.Value);
            }
            else
            {
                _cache.TryRemove(kv.Key, out _);
            }
        }
        return list;
    }

    private void OnAdvertisementReceived(
        BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementReceivedEventArgs args)
    {
        var addr = args.BluetoothAddress;
        var formatted = FormatMac(addr);
        var entry = _cache.GetOrAdd(addr, _ => new BleAdvertisementEntry
        {
            BluetoothAddress = addr,
            FormattedAddress = formatted,
        });

        var adv = args.Advertisement;
        if (!string.IsNullOrWhiteSpace(adv.LocalName))
        {
            entry.LocalName = adv.LocalName.Trim();
        }
        if (adv.ServiceUuids is { Count: > 0 })
        {
            var uuids = new HashSet<string>(entry.ServiceUuids, StringComparer.OrdinalIgnoreCase);
            foreach (var guid in adv.ServiceUuids)
            {
                uuids.Add(guid.ToString());
            }
            entry.ServiceUuids = [.. uuids];
        }
        if (adv.ManufacturerData is { Count: > 0 })
        {
            foreach (var mfg in adv.ManufacturerData)
            {
                entry.ManufacturerData[mfg.CompanyId] = mfg.Data.ToArray();
            }
        }
        entry.Rssi = args.RawSignalStrengthInDBm;
        entry.LastSeenUtc = DateTimeOffset.UtcNow;
    }

    private void OnWatcherStopped(
        BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        _started = false;
        if (args.Error != Windows.Devices.Bluetooth.BluetoothError.Success)
        {
            LastError = args.Error.ToString();
        }
    }

    public static string FormatMac(ulong address)
    {
        var bytes = BitConverter.GetBytes(address);
        return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
    }

    public void Stop()
    {
        if (_watcher is not null)
        {
            try
            {
                _watcher.Received -= OnAdvertisementReceived;
                _watcher.Stopped -= OnWatcherStopped;
                _watcher.Stop();
            }
            catch
            {
                // Ignore stop errors.
            }
            _watcher = null;
        }
        _started = false;
    }

    public void Dispose() => Stop();
}
