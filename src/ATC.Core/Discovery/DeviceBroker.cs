using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ATC.Core.Storage;
using ATC.Sdk.Models;

namespace ATC.Core.Discovery;

public sealed record DiscoveredEndpointCandidate(
    PluginManifest Plugin,
    DeviceProfile? Profile,
    ChannelEndpoint Endpoint,
    string DisplayName,
    string LogicalDeviceId,
    string? ResourceLockKey,
    Dictionary<string, object?> DefaultConfig);

/// <summary>
/// Unified multi-mode single-device connection broker &amp; lifecycle state machine:
/// LogicalDevice &lt;-&gt; ChannelEndpoint (Wired / 2.4G / BLE) &lt;-&gt; ConsumerLease.
/// </summary>
public sealed class DeviceBroker : IDisposable
{
    private static readonly HashSet<string> DummySerials = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "0", "0000", "00000000", "000000000000", "FFFFFFFF", "FFFFFFFFFFFF",
        "12345678", "N/A", "NA", "NONE", "UNKNOWN",
    };

    private readonly AtcDatabase _db;
    private readonly PluginCatalog _catalog;
    private readonly Win32HidEnumeratorProxy _hidProxy;
    private readonly WinRtBleScanner _bleScanner;
    private readonly ConcurrentDictionary<string, LogicalDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ManualEndpointMergeRecord> _manualEndpointMerges = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ignoredEndpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _reconcileLock = new(1, 1);
    private readonly ConcurrentDictionary<string, int> _bleMissCounts = new(StringComparer.OrdinalIgnoreCase);
    private const int BleMissThreshold = 3;

    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private volatile int _pollIntervalMs = 2500;

    public TimeSpan PollInterval => TimeSpan.FromMilliseconds(_pollIntervalMs);

    public void SetPollInterval(TimeSpan interval)
    {
        var clampedMs = (int)Math.Clamp(interval.TotalMilliseconds, 500, 60000);
        _pollIntervalMs = clampedMs;
    }

    public Func<LogicalDevice, PluginManifest, Task>? OnDeviceBecameActiveAsync { get; set; }
    public Func<LogicalDevice, string?, string?, Task>? OnDeviceTransportSwitchedAsync { get; set; }
    public Func<string, Task>? OnDeviceShouldStopHostAsync { get; set; }
    public Func<string, Task>? OnDeviceDetachedEndpointAsync { get; set; }
    public event Action<LogicalDevice>? DeviceUpdated;
    public event Action<string>? DeviceRemoved;

    public Func<string, bool>? IsHostActiveChecker { get; set; }

    public DeviceBroker(
        AtcDatabase db,
        PluginCatalog catalog,
        WinRtBleScanner? bleScanner = null,
        Func<List<HidDeviceInfo>>? hidEnumerator = null)
    {
        _db = db;
        _catalog = catalog;
        _bleScanner = bleScanner ?? new WinRtBleScanner();
        _hidProxy = new Win32HidEnumeratorProxy(hidEnumerator ?? Win32HidEnumerator.Enumerate);

        LoadFromDatabase();
    }

    private sealed class Win32HidEnumeratorProxy(Func<List<HidDeviceInfo>> fn)
    {
        public List<HidDeviceInfo> Enumerate() => fn();
    }

    private void LoadFromDatabase()
    {
        foreach (var ep in _db.GetIgnoredEndpoints())
        {
            _ignoredEndpoints.Add(ep);
        }

        foreach (var kv in _db.LoadManualEndpointMerges())
        {
            _manualEndpointMerges[kv.Key] = kv.Value;
        }

        foreach (var dev in _db.LoadAllDevices())
        {
            dev.IsOnline = false;
            dev.Status = dev.IsManuallyDisconnected ? DeviceStatus.Disconnected : DeviceStatus.Offline;
            foreach (var ep in dev.Endpoints)
            {
                ep.State = dev.IsManuallyDisconnected ? EndpointState.Disconnected : EndpointState.Lost;
            }
            HydrateDeviceMetadata(dev);
            _devices[dev.LogicalDeviceId] = dev;
        }
    }

    /// <summary>
    /// Populates or refreshes Capabilities and Controls for all loaded devices from the current PluginCatalog.
    /// Useful after Catalog.Scan() or hot plugin reloads so offline/historical devices never stay with empty controls.
    /// </summary>
    public void HydrateCatalogMetadata()
    {
        foreach (var dev in _devices.Values)
        {
            bool changed = HydrateDeviceMetadata(dev);
            if (changed)
            {
                DeviceUpdated?.Invoke(dev);
            }
        }
    }

    private bool HydrateDeviceMetadata(LogicalDevice dev)
    {
        if (!_catalog.Plugins.TryGetValue(dev.PluginId, out var plugin))
        {
            return false;
        }

        var caps = plugin.GetEffectiveCapabilities(dev.DeviceProfileId);
        plugin.Translations.TryGetValue(plugin.DefaultLocale, out var tr);
        var controls = PluginCatalog.BuildControlsFromCapabilities(caps, tr);

        bool changed =
            dev.Capabilities.Count != caps.Count ||
            dev.Controls.Count != controls.Count ||
            !dev.Capabilities.Select(c => c.Type).SequenceEqual(caps.Select(c => c.Type), StringComparer.OrdinalIgnoreCase) ||
            !dev.Controls.Select(c => c.ControlId).SequenceEqual(controls.Select(c => c.ControlId), StringComparer.OrdinalIgnoreCase);

        dev.Capabilities = caps;
        dev.Controls = controls;
        return changed;
    }

    public IReadOnlyList<LogicalDevice> GetAllDevices() =>
        _devices.Values.OrderByDescending(d => d.IsOnline).ThenBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

    public LogicalDevice? GetDevice(string logicalDeviceId) =>
        _devices.TryGetValue(logicalDeviceId, out var dev) ? dev : null;

    public IReadOnlyList<string> GetIgnoredEndpoints()
    {
        lock (_ignoredEndpoints)
        {
            return [.. _ignoredEndpoints.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)];
        }
    }

    public void StartBackgroundDiscovery(TimeSpan? pollInterval = null)
    {
        if (pollInterval.HasValue)
        {
            SetPollInterval(pollInterval.Value);
        }
        if (_pollTask is not null)
        {
            return;
        }
        _bleScanner.Start();
        _pollCts = new CancellationTokenSource();
        _pollTask = Task.Run(() => PollLoopAsync(_pollCts.Token));
    }

    public async Task StopBackgroundDiscoveryAsync()
    {
        _pollCts?.Cancel();
        _bleScanner.Stop();
        if (_pollTask is not null)
        {
            try
            {
                await _pollTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore timeout/cancellation.
            }
            _pollTask = null;
        }
        _pollCts?.Dispose();
        _pollCts = null;
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ScanOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep discovery resilient.
            }
            try
            {
                await Task.Delay(PollInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task ScanOnceAsync(CancellationToken ct = default)
    {
        var hidList = await Task.Run(_hidProxy.Enumerate, ct).ConfigureAwait(false);
        var bleList = _bleScanner.GetActiveEntries(TimeSpan.FromSeconds(25));

        var candidates = new List<DiscoveredEndpointCandidate>();
        candidates.AddRange(MatchHidCandidates(hidList));
        candidates.AddRange(MatchBleCandidates(bleList));

        await ReconcileCandidatesAsync(candidates, ct).ConfigureAwait(false);
    }

    public async Task ReconcileCandidatesAsync(
        IReadOnlyList<DiscoveredEndpointCandidate> rawCandidates,
        CancellationToken ct = default)
    {
        var toActivate = new List<(LogicalDevice Device, PluginManifest Plugin)>();
        var toSwitch = new List<(LogicalDevice Device, string? OldEp, string? NewEp)>();
        var toStop = new List<string>();
        var updatedDevices = new List<LogicalDevice>();

        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var runningProcs = DetectRunningProcessNames();
            var filteredByIgnore = new List<DiscoveredEndpointCandidate>();
            lock (_ignoredEndpoints)
            {
                foreach (var cand in rawCandidates)
                {
                    if (!_ignoredEndpoints.Contains(cand.Endpoint.EndpointKey))
                    {
                        filteredByIgnore.Add(cand);
                    }
                }
            }

            // Group physically discovered endpoints by LogicalDeviceId (or existing CanonicalUid mapping).
            var grouped = new Dictionary<string, List<DiscoveredEndpointCandidate>>(StringComparer.OrdinalIgnoreCase);
            foreach (var cand in filteredByIgnore)
            {
                var targetId = ResolveExistingLogicalIdForEndpoint(cand) ?? cand.LogicalDeviceId;
                if (!grouped.TryGetValue(targetId, out var list))
                {
                    list = [];
                    grouped[targetId] = list;
                }
                list.Add(cand);
            }

            // BLE advertisement miss tolerance when device is connected or within grace window.
            foreach (var existing in _devices.Values)
            {
                if (!existing.IsOnline || existing.IsManuallyDisconnected)
                {
                    continue;
                }
                if (existing.ActiveTransport == TransportKind.Ble)
                {
                    if (grouped.ContainsKey(existing.LogicalDeviceId))
                    {
                        _bleMissCounts.TryRemove(existing.LogicalDeviceId, out _);
                        continue;
                    }

                    bool hostActive = IsHostActiveChecker?.Invoke(existing.LogicalDeviceId) ?? false;
                    if (hostActive)
                    {
                        _bleMissCounts.TryRemove(existing.LogicalDeviceId, out _);
                        if (existing.Endpoints.FirstOrDefault(e => e.EndpointKey == existing.ActiveEndpointKey) is { } activeEp &&
                            _catalog.Plugins.TryGetValue(existing.PluginId, out var pl))
                        {
                            grouped[existing.LogicalDeviceId] =
                            [
                                new DiscoveredEndpointCandidate(
                                    pl,
                                    pl.GetDeviceProfile(existing.DeviceProfileId),
                                    activeEp,
                                    existing.DisplayName,
                                    existing.LogicalDeviceId,
                                    existing.ResourceLockKey,
                                    new())
                            ];
                        }
                    }
                    else
                    {
                        var misses = _bleMissCounts.AddOrUpdate(existing.LogicalDeviceId, 1, (_, prev) => prev + 1);
                        if (misses < BleMissThreshold &&
                            existing.Endpoints.FirstOrDefault(e => e.EndpointKey == existing.ActiveEndpointKey) is { } activeEp &&
                            _catalog.Plugins.TryGetValue(existing.PluginId, out var pl))
                        {
                            grouped[existing.LogicalDeviceId] =
                            [
                                new DiscoveredEndpointCandidate(
                                    pl,
                                    pl.GetDeviceProfile(existing.DeviceProfileId),
                                    activeEp,
                                    existing.DisplayName,
                                    existing.LogicalDeviceId,
                                    existing.ResourceLockKey,
                                    new())
                            ];
                        }
                    }
                }
            }

            foreach (var kv in grouped)
            {
                ct.ThrowIfCancellationRequested();
                var lid = kv.Key;
                var items = kv.Value;
                var primaryCand = items[0];
                var plugin = primaryCand.Plugin;
                var now = DateTimeOffset.UtcNow;

                var isNew = !_devices.TryGetValue(lid, out var dev);
                if (dev is null)
                {
                    dev = new LogicalDevice
                    {
                        LogicalDeviceId = lid,
                        PluginId = plugin.Id,
                        DeviceProfileId = primaryCand.Profile?.Id,
                        DisplayName = primaryCand.DisplayName,
                        SerialNumber = primaryCand.Endpoint.SerialNumber,
                        ResourceLockKey = primaryCand.ResourceLockKey,
                        FirstSeenUtc = now,
                        Config = new Dictionary<string, object?>(primaryCand.DefaultConfig),
                    };
                    _devices[lid] = dev;
                }
                else
                {
                    dev.PluginId = plugin.Id;
                    dev.DeviceProfileId ??= primaryCand.Profile?.Id;
                    if (!string.IsNullOrWhiteSpace(primaryCand.DisplayName))
                    {
                        dev.DisplayName = primaryCand.DisplayName;
                    }
                    dev.SerialNumber ??= primaryCand.Endpoint.SerialNumber;
                    dev.ResourceLockKey = primaryCand.ResourceLockKey ?? dev.ResourceLockKey;
                    foreach (var defKv in primaryCand.DefaultConfig)
                    {
                        dev.Config.TryAdd(defKv.Key, defKv.Value);
                    }
                }

                // Merge discovered physical endpoints into LogicalDevice.Endpoints
                var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in items)
                {
                    seenKeys.Add(item.Endpoint.EndpointKey);
                    var existingEp = dev.Endpoints.FirstOrDefault(e =>
                        e.EndpointKey.Equals(item.Endpoint.EndpointKey, StringComparison.OrdinalIgnoreCase));
                    if (existingEp is null)
                    {
                        dev.Endpoints.Add(item.Endpoint);
                    }
                    else
                    {
                        existingEp.Transport = item.Endpoint.Transport;
                        existingEp.DevicePath = item.Endpoint.DevicePath;
                        existingEp.Vid = item.Endpoint.Vid;
                        existingEp.Pid = item.Endpoint.Pid;
                        existingEp.BleAddress = item.Endpoint.BleAddress;
                        existingEp.SerialNumber = item.Endpoint.SerialNumber ?? existingEp.SerialNumber;
                        existingEp.Priority = item.Endpoint.Priority;
                        existingEp.RawInfo = item.Endpoint.RawInfo;
                        existingEp.LastSeenUtc = now;
                        existingEp.State = EndpointState.Available;
                    }
                }

                foreach (var ep in dev.Endpoints)
                {
                    if (!seenKeys.Contains(ep.EndpointKey))
                    {
                        ep.State = EndpointState.Lost;
                    }
                }

                dev.LastSeenUtc = now;
                var caps = plugin.GetEffectiveCapabilities(dev.DeviceProfileId);
                dev.Capabilities = caps;
                plugin.Translations.TryGetValue(plugin.DefaultLocale, out var tr);
                dev.Controls = PluginCatalog.BuildControlsFromCapabilities(caps, tr);

                var conflicts = plugin.GetEffectiveConflictingProcesses(dev.DeviceProfileId);
                dev.RunningConflicts = conflicts.Where(c => runningProcs.Contains(c.ToLowerInvariant())).ToList();

                if (dev.IsManuallyDisconnected)
                {
                    dev.IsOnline = false;
                    dev.Status = DeviceStatus.Disconnected;
                    foreach (var ep in dev.Endpoints.Where(e => e.State != EndpointState.Lost))
                    {
                        ep.State = EndpointState.Disconnected;
                    }
                    _db.UpsertLogicalDevice(dev);
                    updatedDevices.Add(dev);
                    continue;
                }

                var oldEpKey = dev.ActiveEndpointKey;
                var wasOnline = dev.IsOnline;
                var winner = SelectWinningEndpoint(dev);
                if (winner is not null)
                {
                    dev.IsOnline = true;
                    if (dev.Status is DeviceStatus.Offline or DeviceStatus.Disconnected)
                    {
                        dev.Status = DeviceStatus.Online;
                    }
                    dev.ActiveTransport = winner.Transport;
                    dev.ActiveEndpointKey = winner.EndpointKey;
                    foreach (var ep in dev.Endpoints)
                    {
                        if (ep.EndpointKey == winner.EndpointKey)
                        {
                            ep.State = EndpointState.Active;
                        }
                        else if (ep.State != EndpointState.Lost)
                        {
                            ep.State = EndpointState.Standby;
                        }
                    }

                    if (isNew || !wasOnline)
                    {
                        toActivate.Add((dev, plugin));
                    }
                    else if (!string.Equals(oldEpKey, winner.EndpointKey, StringComparison.OrdinalIgnoreCase))
                    {
                        toSwitch.Add((dev, oldEpKey, winner.EndpointKey));
                    }
                }

                _db.UpsertLogicalDevice(dev);
                updatedDevices.Add(dev);
            }

            // Mark devices not seen in this pass as Offline (unless manually disconnected)
            foreach (var dev in _devices.Values)
            {
                if (grouped.ContainsKey(dev.LogicalDeviceId))
                {
                    continue;
                }
                if (dev.IsOnline)
                {
                    dev.IsOnline = false;
                    dev.Status = dev.IsManuallyDisconnected ? DeviceStatus.Disconnected : DeviceStatus.Offline;
                    foreach (var ep in dev.Endpoints)
                    {
                        ep.State = dev.IsManuallyDisconnected ? EndpointState.Disconnected : EndpointState.Lost;
                    }
                    RevokeAllLeasesInternal(dev);
                    _db.UpsertLogicalDevice(dev);
                    toStop.Add(dev.LogicalDeviceId);
                    updatedDevices.Add(dev);
                }
            }
        }
        finally
        {
            _reconcileLock.Release();
        }

        // Dispatch async callbacks outside _reconcileLock so host registration can safely merge UIDs.
        foreach (var devId in toStop)
        {
            if (OnDeviceShouldStopHostAsync is not null)
            {
                await OnDeviceShouldStopHostAsync(devId).ConfigureAwait(false);
            }
        }

        foreach (var (dev, oldEp, newEp) in toSwitch)
        {
            ReplaceEndpointLease(dev, oldEp, newEp);
            if (OnDeviceTransportSwitchedAsync is not null)
            {
                await OnDeviceTransportSwitchedAsync(dev, oldEp, newEp).ConfigureAwait(false);
            }
        }

        foreach (var (dev, plugin) in toActivate)
        {
            AcquireLeaseInternal(dev, "host_instance");
            if (OnDeviceBecameActiveAsync is not null)
            {
                await OnDeviceBecameActiveAsync(dev, plugin).ConfigureAwait(false);
            }
        }

        foreach (var dev in updatedDevices)
        {
            DeviceUpdated?.Invoke(dev);
        }
    }

    /// <summary>
    /// Secondary normalization after protocol handshake reads the true hardware UID.
    /// Merges two separately discovered endpoints (e.g. wired + 2.4G dongle) into one LogicalDevice.
    /// </summary>
    public async Task<LogicalDevice?> MergeCanonicalUidAsync(
        string currentLogicalId,
        string canonicalUid,
        string? resolvedProfileId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(canonicalUid))
        {
            return GetDevice(currentLogicalId);
        }

        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_devices.TryGetValue(currentLogicalId, out var source))
            {
                return null;
            }

            var target = _devices.Values.FirstOrDefault(d =>
                !d.LogicalDeviceId.Equals(currentLogicalId, StringComparison.OrdinalIgnoreCase) &&
                d.PluginId.Equals(source.PluginId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(d.CanonicalUid, canonicalUid, StringComparison.OrdinalIgnoreCase));

            if (target is null)
            {
                source.CanonicalUid = canonicalUid;
                if (!string.IsNullOrWhiteSpace(resolvedProfileId))
                {
                    source.DeviceProfileId = resolvedProfileId;
                }
                _db.UpsertLogicalDevice(source);
                DeviceUpdated?.Invoke(source);
                return source;
            }

            // Merge source endpoints & config defaults into canonical target, keeping target's persisted config.
            foreach (var ep in source.Endpoints)
            {
                if (!target.Endpoints.Any(e => e.EndpointKey.Equals(ep.EndpointKey, StringComparison.OrdinalIgnoreCase)))
                {
                    target.Endpoints.Add(ep);
                }
            }
            foreach (var cfgKv in source.Config)
            {
                target.Config.TryAdd(cfgKv.Key, cfgKv.Value);
            }
            if (!string.IsNullOrWhiteSpace(resolvedProfileId))
            {
                target.DeviceProfileId = resolvedProfileId;
            }
            target.LastSeenUtc = DateTimeOffset.UtcNow;
            target.IsOnline = target.IsOnline || source.IsOnline;

            var winner = SelectWinningEndpoint(target);
            if (winner is not null)
            {
                target.ActiveTransport = winner.Transport;
                target.ActiveEndpointKey = winner.EndpointKey;
                target.Status = target.IsManuallyDisconnected ? DeviceStatus.Disconnected : DeviceStatus.Online;
            }

            _devices.TryRemove(source.LogicalDeviceId, out _);
            _db.DeleteDevice(source.LogicalDeviceId);
            _db.UpsertLogicalDevice(target);

            DeviceRemoved?.Invoke(source.LogicalDeviceId);
            DeviceUpdated?.Invoke(target);
            return target;
        }
        finally
        {
            _reconcileLock.Release();
        }
    }

    /// <summary>
    /// Manually merges <paramref name="sourceLogicalId"/> into <paramref name="targetLogicalId"/>
    /// (e.g. combining a mouse/keyboard's wired USB and 2.4G dongle cards into one multi-mode LogicalDevice)
    /// and persists the endpoint-to-device mapping to SQLite.
    /// </summary>
    public async Task<LogicalDevice?> MergeLogicalDevicesAsync(
        string sourceLogicalId,
        string targetLogicalId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceLogicalId) ||
            string.IsNullOrWhiteSpace(targetLogicalId) ||
            string.Equals(sourceLogicalId, targetLogicalId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        LogicalDevice? target;
        string? oldActiveEp;
        string? newActiveEp = null;
        bool transportSwitched = false;
        bool stopSourceHost = false;

        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_devices.TryGetValue(sourceLogicalId, out var source) ||
                !_devices.TryGetValue(targetLogicalId, out target))
            {
                return null;
            }
            if (!source.PluginId.Equals(target.PluginId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("仅支持合并同一插件下的设备通道。");
            }

            oldActiveEp = target.ActiveEndpointKey;
            stopSourceHost = source.IsOnline;

            foreach (var ep in source.Endpoints)
            {
                var existing = target.Endpoints.FirstOrDefault(e =>
                    e.EndpointKey.Equals(ep.EndpointKey, StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    target.Endpoints.Add(ep);
                }

                var rec = new ManualEndpointMergeRecord
                {
                    EndpointKey = ep.EndpointKey,
                    TargetLogicalDeviceId = target.LogicalDeviceId,
                    OriginalLogicalDeviceId = source.LogicalDeviceId,
                    PluginId = target.PluginId,
                };
                _manualEndpointMerges[ep.EndpointKey] = rec;
                _db.UpsertManualEndpointMerge(rec);
            }

            foreach (var cfgKv in source.Config)
            {
                target.Config.TryAdd(cfgKv.Key, cfgKv.Value);
            }

            if (string.IsNullOrWhiteSpace(target.SerialNumber) && !string.IsNullOrWhiteSpace(source.SerialNumber))
            {
                target.SerialNumber = source.SerialNumber;
            }
            if (string.IsNullOrWhiteSpace(target.CanonicalUid) && !string.IsNullOrWhiteSpace(source.CanonicalUid))
            {
                target.CanonicalUid = source.CanonicalUid;
            }
            target.LastTelemetry ??= source.LastTelemetry;
            target.LastSeenUtc = DateTimeOffset.UtcNow;

            var winner = SelectWinningEndpoint(target);
            if (winner is not null && !target.IsManuallyDisconnected)
            {
                target.IsOnline = target.IsOnline || source.IsOnline;
                target.Status = target.IsOnline ? DeviceStatus.Online : DeviceStatus.Offline;
                target.ActiveTransport = winner.Transport;
                target.ActiveEndpointKey = winner.EndpointKey;
                newActiveEp = winner.EndpointKey;
                foreach (var ep in target.Endpoints)
                {
                    if (ep.EndpointKey.Equals(winner.EndpointKey, StringComparison.OrdinalIgnoreCase))
                    {
                        ep.State = target.IsOnline ? EndpointState.Active : EndpointState.Lost;
                    }
                    else if (ep.State != EndpointState.Lost && ep.State != EndpointState.Disconnected)
                    {
                        ep.State = EndpointState.Standby;
                    }
                }
                transportSwitched = target.IsOnline &&
                                    !string.IsNullOrEmpty(oldActiveEp) &&
                                    !string.Equals(oldActiveEp, newActiveEp, StringComparison.OrdinalIgnoreCase);
            }

            _devices.TryRemove(source.LogicalDeviceId, out _);
            _db.DeleteDevice(source.LogicalDeviceId);
            _db.UpsertLogicalDevice(target);
        }
        finally
        {
            _reconcileLock.Release();
        }

        if (stopSourceHost && OnDeviceShouldStopHostAsync is not null)
        {
            await OnDeviceShouldStopHostAsync(sourceLogicalId).ConfigureAwait(false);
        }
        if (transportSwitched && target is not null && OnDeviceTransportSwitchedAsync is not null)
        {
            await OnDeviceTransportSwitchedAsync(target, oldActiveEp, newActiveEp).ConfigureAwait(false);
        }

        DeviceRemoved?.Invoke(sourceLogicalId);
        if (target is not null)
        {
            DeviceUpdated?.Invoke(target);
        }
        return target;
    }

    /// <summary>
    /// Splits secondary (or specified) physical endpoints out of a multi-channel LogicalDevice
    /// back into standalone LogicalDevices and removes their persisted manual merge mappings.
    /// </summary>
    public async Task<IReadOnlyList<LogicalDevice>> SplitLogicalDeviceAsync(
        string logicalDeviceId,
        string? endpointKeyToSplit = null,
        CancellationToken ct = default)
    {
        var created = new List<LogicalDevice>();
        LogicalDevice? primary = null;
        var toActivate = new List<(LogicalDevice Device, PluginManifest Plugin)>();

        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_devices.TryGetValue(logicalDeviceId, out primary) || primary.Endpoints.Count <= 1)
            {
                return created;
            }

            var endpointsToSplit = !string.IsNullOrWhiteSpace(endpointKeyToSplit)
                ? primary.Endpoints.Where(e => e.EndpointKey.Equals(endpointKeyToSplit, StringComparison.OrdinalIgnoreCase)).ToList()
                : primary.Endpoints.Where(e => !string.Equals(e.EndpointKey, primary.ActiveEndpointKey, StringComparison.OrdinalIgnoreCase)).ToList();

            if (endpointsToSplit.Count == 0 && primary.Endpoints.Count > 1)
            {
                endpointsToSplit.Add(primary.Endpoints[^1]);
            }
            if (endpointsToSplit.Count >= primary.Endpoints.Count)
            {
                endpointsToSplit.RemoveAt(0);
            }

            _catalog.Plugins.TryGetValue(primary.PluginId, out var plugin);
            var now = DateTimeOffset.UtcNow;

            foreach (var ep in endpointsToSplit)
            {
                primary.Endpoints.Remove(ep);
                _db.DeleteChannelEndpoint(ep.EndpointKey);

                string? savedOrigId = null;
                if (_manualEndpointMerges.TryRemove(ep.EndpointKey, out var mergeRec))
                {
                    savedOrigId = mergeRec.OriginalLogicalDeviceId;
                }
                _db.DeleteManualEndpointMerge(ep.EndpointKey);

                string newId = !string.IsNullOrWhiteSpace(savedOrigId) && !_devices.ContainsKey(savedOrigId)
                    ? savedOrigId
                    : $"{primary.PluginId}:split:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ep.EndpointKey)))[..12].ToLowerInvariant()}";

                bool epOnline = ep.State is EndpointState.Active or EndpointState.Standby or EndpointState.Available;
                ep.State = epOnline ? EndpointState.Active : EndpointState.Lost;

                var splitDev = new LogicalDevice
                {
                    LogicalDeviceId = newId,
                    PluginId = primary.PluginId,
                    DeviceProfileId = primary.DeviceProfileId,
                    DisplayName = primary.DisplayName,
                    SerialNumber = ep.SerialNumber,
                    ResourceLockKey = primary.ResourceLockKey,
                    PreferredTransport = TransportPreference.Auto,
                    ActiveTransport = ep.Transport,
                    ActiveEndpointKey = ep.EndpointKey,
                    IsOnline = epOnline,
                    Status = epOnline ? DeviceStatus.Online : DeviceStatus.Offline,
                    Config = new Dictionary<string, object?>(primary.Config),
                    FirstSeenUtc = now,
                    LastSeenUtc = now,
                    Endpoints = [ep],
                };
                HydrateDeviceMetadata(splitDev);
                _devices[splitDev.LogicalDeviceId] = splitDev;
                _db.UpsertLogicalDevice(splitDev);
                created.Add(splitDev);

                if (epOnline && plugin is not null)
                {
                    toActivate.Add((splitDev, plugin));
                }
            }

            var remainingWinner = SelectWinningEndpoint(primary);
            if (remainingWinner is not null)
            {
                primary.ActiveTransport = remainingWinner.Transport;
                primary.ActiveEndpointKey = remainingWinner.EndpointKey;
            }
            _db.UpsertLogicalDevice(primary);
        }
        finally
        {
            _reconcileLock.Release();
        }

        foreach (var (dev, pl) in toActivate)
        {
            if (OnDeviceBecameActiveAsync is not null)
            {
                await OnDeviceBecameActiveAsync(dev, pl).ConfigureAwait(false);
            }
        }

        if (primary is not null)
        {
            DeviceUpdated?.Invoke(primary);
        }
        foreach (var dev in created)
        {
            DeviceUpdated?.Invoke(dev);
        }
        return created;
    }

    public async Task<LogicalDevice?> SetPreferredTransportAsync(
        string logicalDeviceId,
        TransportPreference preference,
        CancellationToken ct = default)
    {
        LogicalDevice? dev;
        string? oldEp;
        string? newEp = null;
        bool switched = false;

        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_devices.TryGetValue(logicalDeviceId, out dev))
            {
                return null;
            }
            dev.PreferredTransport = preference;
            oldEp = dev.ActiveEndpointKey;

            var winner = SelectWinningEndpoint(dev);
            if (winner is not null && !dev.IsManuallyDisconnected)
            {
                newEp = winner.EndpointKey;
                dev.ActiveTransport = winner.Transport;
                dev.ActiveEndpointKey = winner.EndpointKey;
                foreach (var ep in dev.Endpoints)
                {
                    if (ep.EndpointKey == winner.EndpointKey)
                    {
                        ep.State = EndpointState.Active;
                    }
                    else if (ep.State != EndpointState.Lost)
                    {
                        ep.State = EndpointState.Standby;
                    }
                }
                switched = !string.Equals(oldEp, newEp, StringComparison.OrdinalIgnoreCase);
                if (switched)
                {
                    ReplaceEndpointLease(dev, oldEp, newEp);
                }
            }

            _db.UpsertLogicalDevice(dev);
            DeviceUpdated?.Invoke(dev);
        }
        finally
        {
            _reconcileLock.Release();
        }

        if (switched && dev is not null && OnDeviceTransportSwitchedAsync is not null)
        {
            await OnDeviceTransportSwitchedAsync(dev, oldEp, newEp).ConfigureAwait(false);
        }
        return dev;
    }

    public async Task<LogicalDevice?> DisconnectDeviceAsync(string logicalDeviceId, CancellationToken ct = default)
    {
        LogicalDevice? dev;
        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_devices.TryGetValue(logicalDeviceId, out dev))
            {
                return null;
            }
            dev.IsManuallyDisconnected = true;
            dev.IsOnline = false;
            dev.Status = DeviceStatus.Disconnected;
            foreach (var ep in dev.Endpoints)
            {
                if (ep.State != EndpointState.Lost)
                {
                    ep.State = EndpointState.Disconnected;
                }
            }
            RevokeAllLeasesInternal(dev);
            _db.UpsertLogicalDevice(dev);
        }
        finally
        {
            _reconcileLock.Release();
        }

        if (OnDeviceShouldStopHostAsync is not null)
        {
            await OnDeviceShouldStopHostAsync(logicalDeviceId).ConfigureAwait(false);
        }
        DeviceUpdated?.Invoke(dev);
        return dev;
    }

    public async Task<LogicalDevice?> ReconnectDeviceAsync(string logicalDeviceId, CancellationToken ct = default)
    {
        LogicalDevice? dev;
        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_devices.TryGetValue(logicalDeviceId, out dev))
            {
                return null;
            }
            dev.IsManuallyDisconnected = false;
            dev.Status = DeviceStatus.Offline;
            foreach (var ep in dev.Endpoints)
            {
                if (ep.State == EndpointState.Disconnected)
                {
                    ep.State = EndpointState.Available;
                }
            }
            _db.UpsertLogicalDevice(dev);
            DeviceUpdated?.Invoke(dev);
        }
        finally
        {
            _reconcileLock.Release();
        }

        await ScanOnceAsync(ct).ConfigureAwait(false);
        return GetDevice(logicalDeviceId);
    }

    public async Task<bool> DeleteDeviceAsync(string logicalDeviceId, bool ignoreEndpoint, CancellationToken ct = default)
    {
        LogicalDevice? removed;
        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_devices.TryRemove(logicalDeviceId, out removed))
            {
                return false;
            }

            RevokeAllLeasesInternal(removed);
            if (ignoreEndpoint)
            {
                lock (_ignoredEndpoints)
                {
                    foreach (var ep in removed.Endpoints)
                    {
                        _ignoredEndpoints.Add(ep.EndpointKey);
                        _db.AddIgnoredEndpoint(ep.EndpointKey, removed.LogicalDeviceId, removed.DisplayName);
                    }
                    if (!string.IsNullOrWhiteSpace(removed.ActiveEndpointKey))
                    {
                        _ignoredEndpoints.Add(removed.ActiveEndpointKey);
                        _db.AddIgnoredEndpoint(removed.ActiveEndpointKey, removed.LogicalDeviceId, removed.DisplayName);
                    }
                }
            }
            foreach (var kv in _manualEndpointMerges.Where(x => x.Value.TargetLogicalDeviceId.Equals(logicalDeviceId, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _manualEndpointMerges.TryRemove(kv.Key, out _);
            }
            _db.DeleteDevice(logicalDeviceId);
        }
        finally
        {
            _reconcileLock.Release();
        }

        if (OnDeviceShouldStopHostAsync is not null)
        {
            await OnDeviceShouldStopHostAsync(logicalDeviceId).ConfigureAwait(false);
        }
        DeviceRemoved?.Invoke(logicalDeviceId);
        return true;
    }

    public async Task UnignoreEndpointAsync(string endpointKey, CancellationToken ct = default)
    {
        lock (_ignoredEndpoints)
        {
            _ignoredEndpoints.Remove(endpointKey);
        }
        _db.RemoveIgnoredEndpoint(endpointKey);
        await ScanOnceAsync(ct).ConfigureAwait(false);
    }

    public void UpdateDeviceConfig(string logicalDeviceId, Dictionary<string, object?> config, bool merge = true)
    {
        if (!_devices.TryGetValue(logicalDeviceId, out var dev))
        {
            return;
        }
        if (!merge)
        {
            dev.Config = new Dictionary<string, object?>(config);
        }
        else
        {
            foreach (var kv in config)
            {
                dev.Config[kv.Key] = kv.Value;
            }
        }
        _db.UpsertLogicalDevice(dev);
        DeviceUpdated?.Invoke(dev);
    }

    public void UpdateDeviceProfileAndStatus(
        string logicalDeviceId,
        DeviceStatus status,
        string? activeProfileId = null,
        TelemetrySnapshot? telemetry = null,
        bool markRefreshed = false)
    {
        if (!_devices.TryGetValue(logicalDeviceId, out var dev))
        {
            return;
        }
        if (!dev.IsManuallyDisconnected)
        {
            dev.Status = status;
        }
        if (!string.IsNullOrWhiteSpace(activeProfileId) &&
            !string.Equals(dev.DeviceProfileId, activeProfileId, StringComparison.OrdinalIgnoreCase))
        {
            dev.DeviceProfileId = activeProfileId;
            if (_catalog.Plugins.TryGetValue(dev.PluginId, out var plugin))
            {
                var caps = plugin.GetEffectiveCapabilities(activeProfileId);
                dev.Capabilities = caps;
                plugin.Translations.TryGetValue(plugin.DefaultLocale, out var tr);
                dev.Controls = PluginCatalog.BuildControlsFromCapabilities(caps, tr);
            }
        }
        if (telemetry is not null)
        {
            dev.LastTelemetry = telemetry;
        }
        if (markRefreshed)
        {
            dev.LastRefreshedUtc = DateTimeOffset.UtcNow;
        }
        _db.UpsertLogicalDevice(dev);
        DeviceUpdated?.Invoke(dev);
    }

    public ConsumerLease? AcquireLease(string logicalDeviceId, string consumerName)
    {
        if (!_devices.TryGetValue(logicalDeviceId, out var dev))
        {
            return null;
        }
        var lease = AcquireLeaseInternal(dev, consumerName);
        DeviceUpdated?.Invoke(dev);
        return lease;
    }

    private static ConsumerLease AcquireLeaseInternal(LogicalDevice dev, string consumerName)
    {
        var epKey = dev.ActiveEndpointKey ?? dev.Endpoints.FirstOrDefault()?.EndpointKey ?? string.Empty;
        var existing = dev.ActiveLeases.FirstOrDefault(l =>
            l.ConsumerName.Equals(consumerName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.EndpointKey = epKey;
            return existing;
        }
        var lease = new ConsumerLease
        {
            ConsumerName = consumerName,
            LogicalDeviceId = dev.LogicalDeviceId,
            EndpointKey = epKey,
        };
        dev.ActiveLeases.Add(lease);
        return lease;
    }

    private static void ReplaceEndpointLease(LogicalDevice dev, string? oldEpKey, string? newEpKey)
    {
        if (string.IsNullOrWhiteSpace(newEpKey))
        {
            return;
        }
        foreach (var lease in dev.ActiveLeases)
        {
            if (string.IsNullOrEmpty(oldEpKey) ||
                lease.EndpointKey.Equals(oldEpKey, StringComparison.OrdinalIgnoreCase))
            {
                lease.EndpointKey = newEpKey;
                lease.AcquiredAtUtc = DateTimeOffset.UtcNow;
            }
        }
    }

    private static void RevokeAllLeasesInternal(LogicalDevice dev)
    {
        dev.ActiveLeases.Clear();
    }

    private string? ResolveExistingLogicalIdForEndpoint(DiscoveredEndpointCandidate cand)
    {
        if (_manualEndpointMerges.TryGetValue(cand.Endpoint.EndpointKey, out var manual) &&
            manual.PluginId.Equals(cand.Plugin.Id, StringComparison.OrdinalIgnoreCase) &&
            _devices.ContainsKey(manual.TargetLogicalDeviceId))
        {
            return manual.TargetLogicalDeviceId;
        }

        var match = _devices.Values.FirstOrDefault(d =>
            d.PluginId.Equals(cand.Plugin.Id, StringComparison.OrdinalIgnoreCase) &&
            d.Endpoints.Any(e => e.EndpointKey.Equals(cand.Endpoint.EndpointKey, StringComparison.OrdinalIgnoreCase)));
        return match?.LogicalDeviceId;
    }

    private static ChannelEndpoint? SelectWinningEndpoint(LogicalDevice dev)
    {
        var alive = dev.Endpoints.Where(e => e.State != EndpointState.Lost).ToList();
        if (alive.Count == 0)
        {
            return null;
        }

        if (dev.PreferredTransport != TransportPreference.Auto &&
            Enum.TryParse<TransportKind>(dev.PreferredTransport.ToString(), out var desired))
        {
            var preferred = alive
                .Where(e => e.Transport == desired)
                .OrderByDescending(e => e.Priority)
                .ThenByDescending(e => e.LastSeenUtc)
                .FirstOrDefault();
            if (preferred is not null)
            {
                return preferred;
            }
        }

        return alive
            .OrderByDescending(e => e.Transport.GetPriority())
            .ThenByDescending(e => e.Priority)
            .ThenByDescending(e => e.LastSeenUtc)
            .FirstOrDefault();
    }

    private List<DiscoveredEndpointCandidate> MatchHidCandidates(List<HidDeviceInfo> hidList)
    {
        var outList = new List<DiscoveredEndpointCandidate>();
        foreach (var hid in hidList)
        {
            var vidHex = $"0x{hid.VendorId:X4}";
            var pidHex = $"0x{hid.ProductId:X4}";

            foreach (var plugin in _catalog.Plugins.Values)
            {
                if (plugin.Id.Equals("langtu.l1", StringComparison.OrdinalIgnoreCase) &&
                    hid.DevicePath.Contains("&mi_03", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool matchedPlugin = false;
                foreach (var (profile, match) in plugin.IterMatchTargets())
                {
                    foreach (var rule in match.UsbHid)
                    {
                        if (rule.ParseVid() != hid.VendorId || rule.ParsePid() != hid.ProductId)
                        {
                            continue;
                        }
                        var reqUp = rule.ParseUsagePage();
                        if (reqUp.HasValue && reqUp.Value != hid.UsagePage)
                        {
                            continue;
                        }
                        var reqU = rule.ParseUsage();
                        if (reqU.HasValue && reqU.Value != hid.Usage)
                        {
                            continue;
                        }
                        if (rule.InterfaceNumber.HasValue && rule.InterfaceNumber != hid.InterfaceNumber)
                        {
                            continue;
                        }

                        var transport = TransportExtensions.ParseTransport(rule.TransportHint);
                        var rawInfo = new Dictionary<string, object?>
                        {
                            ["transport"] = transport.ToProtocolString(),
                            ["vid"] = vidHex,
                            ["pid"] = pidHex,
                            ["usage_page"] = $"0x{hid.UsagePage:X4}",
                            ["usage"] = $"0x{hid.Usage:X4}",
                            ["interface_number"] = hid.InterfaceNumber,
                            ["path"] = hid.DevicePath,
                            ["serial_number"] = hid.SerialNumber,
                            ["product_string"] = hid.ProductString,
                            ["manufacturer_string"] = hid.ManufacturerString,
                            ["release_number"] = hid.VersionNumber,
                        };
                        var lid = NormalizeLogicalDeviceId(
                            plugin.Id,
                            match.LogicalIdStrategy.Namespace,
                            match.LogicalIdStrategy.Fields,
                            rawInfo);
                        var lockTmpl = profile?.ResourceLockKey ?? plugin.ResourceLockKey;
                        var lockKey = RenderLockKey(lockTmpl, plugin.Id, vidHex, pidHex, hid.SerialNumber, "");
                        var epKey = $"hid:{vidHex}:{pidHex}:{hid.DevicePath}";
                        var ep = new ChannelEndpoint
                        {
                            EndpointKey = epKey,
                            Transport = transport,
                            DevicePath = hid.DevicePath,
                            Vid = vidHex,
                            Pid = pidHex,
                            SerialNumber = CleanSerial(hid.SerialNumber),
                            Priority = transport.GetPriority(),
                            State = EndpointState.Available,
                            RawInfo = rawInfo,
                            LastSeenUtc = DateTimeOffset.UtcNow,
                        };
                        var displayName = profile?.Name ??
                                          (!string.IsNullOrWhiteSpace(hid.ProductString)
                                              ? hid.ProductString
                                              : $"{plugin.Name} ({vidHex}:{pidHex})");
                        var defs = profile is not null
                            ? profile.Defaults.ToDictionary(k => k.Key, v => (object?)v.Value)
                            : new Dictionary<string, object?>();

                        outList.Add(new DiscoveredEndpointCandidate(plugin, profile, ep, displayName, lid, lockKey, defs));
                        matchedPlugin = true;
                        break;
                    }
                    if (matchedPlugin) break;
                }
            }
        }
        return outList;
    }

    private List<DiscoveredEndpointCandidate> MatchBleCandidates(List<BleAdvertisementEntry> bleList)
    {
        var outList = new List<DiscoveredEndpointCandidate>();
        foreach (var ble in bleList)
        {
            foreach (var plugin in _catalog.Plugins.Values)
            {
                bool matchedPlugin = false;
                foreach (var (profile, match) in plugin.IterMatchTargets())
                {
                    foreach (var rule in match.Ble)
                    {
                        if (!MatchesBleRule(ble, rule))
                        {
                            continue;
                        }

                        var mfgDict = ble.ManufacturerData.ToDictionary(
                            k => k.Key.ToString(),
                            v => Convert.ToHexString(v.Value).ToLowerInvariant());

                        string? ecoSerial = ExtractEcoFlowSerial(ble.ManufacturerData);

                        var rawInfo = new Dictionary<string, object?>
                        {
                            ["transport"] = "ble",
                            ["ble_address"] = ble.FormattedAddress,
                            ["bluetooth_address_ulong"] = ble.BluetoothAddress,
                            ["mac_address"] = ble.FormattedAddress,
                            ["local_name"] = ble.LocalName,
                            ["service_uuids"] = ble.ServiceUuids,
                            ["manufacturer_data"] = mfgDict,
                            ["rssi"] = ble.Rssi,
                        };
                        if (!string.IsNullOrWhiteSpace(ecoSerial))
                        {
                            rawInfo["serial_number"] = ecoSerial;
                        }

                        var lid = NormalizeLogicalDeviceId(
                            plugin.Id,
                            match.LogicalIdStrategy.Namespace,
                            match.LogicalIdStrategy.Fields,
                            rawInfo);
                        var lockTmpl = profile?.ResourceLockKey ?? plugin.ResourceLockKey;
                        var lockKey = RenderLockKey(lockTmpl, plugin.Id, "", "", ecoSerial ?? "", ble.FormattedAddress);
                        var ep = new ChannelEndpoint
                        {
                            EndpointKey = $"ble:{ble.FormattedAddress}",
                            Transport = TransportKind.Ble,
                            BleAddress = ble.FormattedAddress,
                            SerialNumber = CleanSerial(ecoSerial),
                            Priority = TransportKind.Ble.GetPriority(),
                            State = EndpointState.Available,
                            RawInfo = rawInfo,
                            LastSeenUtc = ble.LastSeenUtc,
                        };
                        var displayName = profile?.Name ??
                                          (!string.IsNullOrWhiteSpace(ble.LocalName)
                                              ? ble.LocalName
                                              : $"{plugin.Name} ({ble.FormattedAddress})");
                        var defs = profile is not null
                            ? profile.Defaults.ToDictionary(k => k.Key, v => (object?)v.Value)
                            : new Dictionary<string, object?>();

                        outList.Add(new DiscoveredEndpointCandidate(plugin, profile, ep, displayName, lid, lockKey, defs));
                        matchedPlugin = true;
                        break;
                    }
                    if (matchedPlugin) break;
                }
            }
        }
        return outList;
    }

    private static bool MatchesBleRule(BleAdvertisementEntry adv, BleMatch rule)
    {
        if (rule.ServiceUuids.Count > 0)
        {
            var advSet = new HashSet<string>(adv.ServiceUuids, StringComparer.OrdinalIgnoreCase);
            if (!rule.ServiceUuids.Any(u => advSet.Contains(u)))
            {
                return false;
            }
        }
        if (!string.IsNullOrEmpty(rule.NamePrefix) &&
            !adv.LocalName.StartsWith(rule.NamePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(rule.NameRegex) &&
            !Regex.IsMatch(adv.LocalName, rule.NameRegex, RegexOptions.IgnoreCase))
        {
            return false;
        }
        if (rule.ManufacturerId.HasValue)
        {
            if (!adv.ManufacturerData.TryGetValue(rule.ManufacturerId.Value, out var payload))
            {
                return false;
            }
            var hex = Convert.ToHexString(payload).ToLowerInvariant();
            if (!string.IsNullOrEmpty(rule.ManufacturerDataPrefix) &&
                !hex.StartsWith(rule.ManufacturerDataPrefix.ToLowerInvariant(), StringComparison.Ordinal))
            {
                return false;
            }
            if (!string.IsNullOrEmpty(rule.ManufacturerDataRegex) &&
                !Regex.IsMatch(hex, rule.ManufacturerDataRegex, RegexOptions.IgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    public static string NormalizeLogicalDeviceId(
        string pluginId,
        string? @namespace,
        List<string> fields,
        Dictionary<string, object?> rawInfo)
    {
        var ns = string.IsNullOrWhiteSpace(@namespace) ? pluginId : @namespace.Trim();
        var ordered = fields.Count > 0
            ? fields
            : ["serial_number", "feature_signature", "mac_address", "vid_pid_path"];

        foreach (var field in ordered)
        {
            if (field == "serial_number")
            {
                var sn = CleanSerial(rawInfo.GetValueOrDefault("serial_number")?.ToString());
                if (sn is not null)
                {
                    return $"{ns}:sn:{sn.ToUpperInvariant()}";
                }
            }
            else if (field == "feature_signature")
            {
                var sig = rawInfo.GetValueOrDefault("feature_signature")?.ToString()?.Trim();
                if (!string.IsNullOrEmpty(sig))
                {
                    return $"{ns}:sig:{sig.ToUpperInvariant()}";
                }
            }
            else if (field == "mac_address")
            {
                var rawMac = rawInfo.GetValueOrDefault("mac_address")?.ToString()
                             ?? rawInfo.GetValueOrDefault("ble_address")?.ToString();
                if (!string.IsNullOrWhiteSpace(rawMac))
                {
                    var cleanMac = new string(rawMac.ToUpperInvariant().Where(c => Uri.IsHexDigit(c)).ToArray());
                    if (cleanMac.Length >= 6)
                    {
                        return $"{ns}:mac:{cleanMac}";
                    }
                }
            }
            else if (field == "vid_pid_path")
            {
                var vid = rawInfo.GetValueOrDefault("vid")?.ToString()?.ToLowerInvariant() ?? "";
                var pid = rawInfo.GetValueOrDefault("pid")?.ToString()?.ToLowerInvariant() ?? "";
                var iface = rawInfo.GetValueOrDefault("interface_number")?.ToString() ?? "";
                var path = rawInfo.GetValueOrDefault("path")?.ToString()
                           ?? rawInfo.GetValueOrDefault("ble_address")?.ToString()
                           ?? "";
                var fp = $"{vid}|{pid}|{iface}|{path}";
                var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fp)))[..16].ToLowerInvariant();
                return $"{ns}:hw:{digest}";
            }
        }

        var fallbackDigest = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rawInfo))))[..16].ToLowerInvariant();
        return $"{ns}:hw:{fallbackDigest}";
    }

    private static string? CleanSerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return null;
        }
        var upper = serial.Trim().ToUpperInvariant();
        if (DummySerials.Contains(upper) || upper.All(c => c == '0') || upper.All(c => c == 'F'))
        {
            return null;
        }
        return serial.Trim();
    }

    private static string? ExtractEcoFlowSerial(Dictionary<int, byte[]> manufacturerData)
    {
        if (!manufacturerData.TryGetValue(46517, out var payload) || payload.Length < 17)
        {
            return null;
        }
        var sn = Encoding.ASCII.GetString(payload, 1, 16).Trim('\0', ' ');
        if (sn.Length >= 8 && sn.All(c => c is >= ' ' and <= '~'))
        {
            return sn;
        }
        return null;
    }

    private static string? RenderLockKey(
        string? template,
        string pluginId,
        string vid,
        string pid,
        string serial,
        string bleAddress)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return null;
        }
        return template
            .Replace("{plugin_id}", pluginId, StringComparison.OrdinalIgnoreCase)
            .Replace("{vid}", string.IsNullOrEmpty(vid) ? "0000" : vid, StringComparison.OrdinalIgnoreCase)
            .Replace("{pid}", string.IsNullOrEmpty(pid) ? "0000" : pid, StringComparison.OrdinalIgnoreCase)
            .Replace("{serial}", string.IsNullOrEmpty(serial) ? "unknown" : serial, StringComparison.OrdinalIgnoreCase)
            .Replace("{ble_address}", string.IsNullOrEmpty(bleAddress) ? "unknown" : bleAddress, StringComparison.OrdinalIgnoreCase);
    }

    private static HashSet<string> DetectRunningProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    names.Add(proc.ProcessName + ".exe");
                }
                catch
                {
                    // Ignore protected processes.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Ignore enumeration failure.
        }
        return names;
    }

    public void Dispose()
    {
        _pollCts?.Cancel();
        _bleScanner.Dispose();
        _reconcileLock.Dispose();
    }
}
