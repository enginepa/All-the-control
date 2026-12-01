using System.Security.Cryptography;
using System.Text.Json;
using ATC.Sdk.Models;
using Microsoft.Data.Sqlite;

namespace ATC.Core.Storage;

public sealed class DeviceGroupRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
}

public sealed class ManualEndpointMergeRecord
{
    public string EndpointKey { get; set; } = string.Empty;
    public string TargetLogicalDeviceId { get; set; } = string.Empty;
    public string? OriginalLogicalDeviceId { get; set; }
    public string PluginId { get; set; } = string.Empty;
}

/// <summary>
/// Portable SQLite WAL store for LogicalDevices, ChannelEndpoints, IgnoredEndpoints,
/// AutomationRules, Gateway Token, and UI Theme preferences.
/// </summary>
public sealed class AtcDatabase : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _connectionString;
    private readonly object _sync = new();
    private bool _disposed;

    public string DatabasePath { get; }

    public AtcDatabase(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS app_settings (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS devices (
                    logical_device_id TEXT PRIMARY KEY,
                    plugin_id TEXT NOT NULL,
                    device_profile_id TEXT,
                    display_name TEXT NOT NULL,
                    canonical_uid TEXT,
                    serial_number TEXT,
                    preferred_transport TEXT NOT NULL DEFAULT 'Auto',
                    active_transport TEXT NOT NULL,
                    active_endpoint_key TEXT,
                    status TEXT NOT NULL DEFAULT 'Offline',
                    is_manually_disconnected INTEGER NOT NULL DEFAULT 0,
                    config_json TEXT NOT NULL DEFAULT '{}',
                    last_telemetry_json TEXT,
                    last_refreshed_utc TEXT,
                    first_seen_utc TEXT NOT NULL,
                    last_seen_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS channel_endpoints (
                    endpoint_key TEXT PRIMARY KEY,
                    logical_device_id TEXT NOT NULL,
                    transport TEXT NOT NULL,
                    device_path TEXT,
                    vid TEXT,
                    pid TEXT,
                    ble_address TEXT,
                    serial_number TEXT,
                    feature_signature TEXT,
                    priority INTEGER NOT NULL DEFAULT 0,
                    state TEXT NOT NULL DEFAULT 'Available',
                    raw_info_json TEXT NOT NULL DEFAULT '{}',
                    last_seen_utc TEXT NOT NULL,
                    FOREIGN KEY (logical_device_id)
                        REFERENCES devices (logical_device_id)
                        ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS ignored_endpoints (
                    endpoint_key TEXT PRIMARY KEY,
                    logical_device_id TEXT,
                    display_name TEXT,
                    ignored_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS automation_rules (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    enabled INTEGER NOT NULL DEFAULT 1,
                    rule_json TEXT NOT NULL,
                    last_triggered_utc TEXT,
                    updated_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS automation_logs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    rule_id TEXT NOT NULL,
                    rule_name TEXT NOT NULL,
                    trigger_device_id TEXT NOT NULL,
                    summary TEXT NOT NULL,
                    executed_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS device_groups (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    created_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS device_group_members (
                    logical_device_id TEXT PRIMARY KEY,
                    group_id TEXT NOT NULL,
                    updated_utc TEXT NOT NULL,
                    FOREIGN KEY (group_id)
                        REFERENCES device_groups (id)
                        ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS manual_endpoint_merges (
                    endpoint_key TEXT PRIMARY KEY,
                    target_logical_device_id TEXT NOT NULL,
                    original_logical_device_id TEXT,
                    plugin_id TEXT NOT NULL,
                    merged_utc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_endpoints_device ON channel_endpoints (logical_device_id);
                CREATE INDEX IF NOT EXISTS idx_group_members_group ON device_group_members (group_id);
                CREATE INDEX IF NOT EXISTS idx_manual_merges_target ON manual_endpoint_merges (target_logical_device_id);
                """;
            cmd.ExecuteNonQuery();
        }
    }

    // -----------------------------------------------------------------------
    // App Settings & WebSocket Token
    // -----------------------------------------------------------------------

    public string? GetSetting(string key)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (key, value, updated_utc)
                VALUES ($key, $val, $ts)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$val", value);
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public string GetOrCreateWsToken()
    {
        var existing = GetSetting("ws_token");
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return existing;
        }
        return ResetWsToken();
    }

    public string ResetWsToken()
    {
        var token = GenerateStrongToken();
        SetSetting("ws_token", token);
        return token;
    }

    public static string GenerateStrongToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    // -----------------------------------------------------------------------
    // Devices & Multi-Mode Channel Endpoints
    // -----------------------------------------------------------------------

    public void UpsertLogicalDevice(LogicalDevice device)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO devices (
                        logical_device_id, plugin_id, device_profile_id, display_name,
                        canonical_uid, serial_number, preferred_transport, active_transport,
                        active_endpoint_key, status, is_manually_disconnected,
                        config_json, last_telemetry_json, last_refreshed_utc,
                        first_seen_utc, last_seen_utc
                    ) VALUES (
                        $id, $pid, $dpid, $name,
                        $cuid, $sn, $pref, $act,
                        $aep, $st, $disc,
                        $cfg, $tel, $ref,
                        $first, $last
                    )
                    ON CONFLICT(logical_device_id) DO UPDATE SET
                        plugin_id = excluded.plugin_id,
                        device_profile_id = COALESCE(excluded.device_profile_id, devices.device_profile_id),
                        display_name = excluded.display_name,
                        canonical_uid = COALESCE(excluded.canonical_uid, devices.canonical_uid),
                        serial_number = COALESCE(excluded.serial_number, devices.serial_number),
                        preferred_transport = excluded.preferred_transport,
                        active_transport = excluded.active_transport,
                        active_endpoint_key = excluded.active_endpoint_key,
                        status = excluded.status,
                        is_manually_disconnected = excluded.is_manually_disconnected,
                        config_json = excluded.config_json,
                        last_telemetry_json = excluded.last_telemetry_json,
                        last_refreshed_utc = excluded.last_refreshed_utc,
                        last_seen_utc = excluded.last_seen_utc;
                    """;
                cmd.Parameters.AddWithValue("$id", device.LogicalDeviceId);
                cmd.Parameters.AddWithValue("$pid", device.PluginId);
                cmd.Parameters.AddWithValue("$dpid", (object?)device.DeviceProfileId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$name", device.DisplayName);
                cmd.Parameters.AddWithValue("$cuid", (object?)device.CanonicalUid ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$sn", (object?)device.SerialNumber ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$pref", device.PreferredTransport.ToString());
                cmd.Parameters.AddWithValue("$act", device.ActiveTransport.ToString());
                cmd.Parameters.AddWithValue("$aep", (object?)device.ActiveEndpointKey ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$st", device.Status.ToString());
                cmd.Parameters.AddWithValue("$disc", device.IsManuallyDisconnected ? 1 : 0);
                cmd.Parameters.AddWithValue("$cfg", JsonSerializer.Serialize(device.Config, JsonOptions));
                cmd.Parameters.AddWithValue("$tel", device.LastTelemetry is null
                    ? DBNull.Value
                    : JsonSerializer.Serialize(device.LastTelemetry, JsonOptions));
                cmd.Parameters.AddWithValue("$ref", device.LastRefreshedUtc?.ToString("O") ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("$first", device.FirstSeenUtc.ToString("O"));
                cmd.Parameters.AddWithValue("$last", device.LastSeenUtc.ToString("O"));
                cmd.ExecuteNonQuery();
            }

            foreach (var ep in device.Endpoints)
            {
                using var epCmd = conn.CreateCommand();
                epCmd.Transaction = tx;
                epCmd.CommandText = """
                    INSERT INTO channel_endpoints (
                        endpoint_key, logical_device_id, transport, device_path,
                        vid, pid, ble_address, serial_number, feature_signature,
                        priority, state, raw_info_json, last_seen_utc
                    ) VALUES (
                        $ek, $lid, $tr, $dp,
                        $vid, $pid, $ble, $sn, $sig,
                        $pri, $st, $raw, $ts
                    )
                    ON CONFLICT(endpoint_key) DO UPDATE SET
                        logical_device_id = excluded.logical_device_id,
                        transport = excluded.transport,
                        device_path = excluded.device_path,
                        vid = excluded.vid,
                        pid = excluded.pid,
                        ble_address = excluded.ble_address,
                        serial_number = excluded.serial_number,
                        feature_signature = excluded.feature_signature,
                        priority = excluded.priority,
                        state = excluded.state,
                        raw_info_json = excluded.raw_info_json,
                        last_seen_utc = excluded.last_seen_utc;
                    """;
                epCmd.Parameters.AddWithValue("$ek", ep.EndpointKey);
                epCmd.Parameters.AddWithValue("$lid", device.LogicalDeviceId);
                epCmd.Parameters.AddWithValue("$tr", ep.Transport.ToString());
                epCmd.Parameters.AddWithValue("$dp", (object?)ep.DevicePath ?? DBNull.Value);
                epCmd.Parameters.AddWithValue("$vid", (object?)ep.Vid ?? DBNull.Value);
                epCmd.Parameters.AddWithValue("$pid", (object?)ep.Pid ?? DBNull.Value);
                epCmd.Parameters.AddWithValue("$ble", (object?)ep.BleAddress ?? DBNull.Value);
                epCmd.Parameters.AddWithValue("$sn", (object?)ep.SerialNumber ?? DBNull.Value);
                epCmd.Parameters.AddWithValue("$sig", (object?)ep.FeatureSignature ?? DBNull.Value);
                epCmd.Parameters.AddWithValue("$pri", ep.Priority);
                epCmd.Parameters.AddWithValue("$st", ep.State.ToString());
                epCmd.Parameters.AddWithValue("$raw", JsonSerializer.Serialize(ep.RawInfo, JsonOptions));
                epCmd.Parameters.AddWithValue("$ts", ep.LastSeenUtc.ToString("O"));
                epCmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public List<LogicalDevice> LoadAllDevices()
    {
        lock (_sync)
        {
            var result = new List<LogicalDevice>();
            var epMap = new Dictionary<string, List<ChannelEndpoint>>(StringComparer.OrdinalIgnoreCase);

            using var conn = OpenConnection();
            using (var epCmd = conn.CreateCommand())
            {
                epCmd.CommandText = "SELECT * FROM channel_endpoints ORDER BY priority DESC, last_seen_utc DESC;";
                using var reader = epCmd.ExecuteReader();
                while (reader.Read())
                {
                    var lid = reader.GetString(reader.GetOrdinal("logical_device_id"));
                    var ep = new ChannelEndpoint
                    {
                        EndpointKey = reader.GetString(reader.GetOrdinal("endpoint_key")),
                        Transport = Enum.TryParse<TransportKind>(reader.GetString(reader.GetOrdinal("transport")), true, out var tr) ? tr : TransportKind.UsbHid,
                        DevicePath = reader.IsDBNull(reader.GetOrdinal("device_path")) ? null : reader.GetString(reader.GetOrdinal("device_path")),
                        Vid = reader.IsDBNull(reader.GetOrdinal("vid")) ? null : reader.GetString(reader.GetOrdinal("vid")),
                        Pid = reader.IsDBNull(reader.GetOrdinal("pid")) ? null : reader.GetString(reader.GetOrdinal("pid")),
                        BleAddress = reader.IsDBNull(reader.GetOrdinal("ble_address")) ? null : reader.GetString(reader.GetOrdinal("ble_address")),
                        SerialNumber = reader.IsDBNull(reader.GetOrdinal("serial_number")) ? null : reader.GetString(reader.GetOrdinal("serial_number")),
                        FeatureSignature = reader.IsDBNull(reader.GetOrdinal("feature_signature")) ? null : reader.GetString(reader.GetOrdinal("feature_signature")),
                        Priority = reader.GetInt32(reader.GetOrdinal("priority")),
                        State = Enum.TryParse<EndpointState>(reader.GetString(reader.GetOrdinal("state")), true, out var st) ? st : EndpointState.Available,
                        RawInfo = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(reader.GetOrdinal("raw_info_json")), JsonOptions) ?? new(),
                        LastSeenUtc = DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("last_seen_utc"))),
                    };
                    if (!epMap.TryGetValue(lid, out var list))
                    {
                        list = [];
                        epMap[lid] = list;
                    }
                    list.Add(ep);
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM devices ORDER BY last_seen_utc DESC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var lid = reader.GetString(reader.GetOrdinal("logical_device_id"));
                    var telRaw = reader.IsDBNull(reader.GetOrdinal("last_telemetry_json")) ? null : reader.GetString(reader.GetOrdinal("last_telemetry_json"));
                    var refRaw = reader.IsDBNull(reader.GetOrdinal("last_refreshed_utc")) ? null : reader.GetString(reader.GetOrdinal("last_refreshed_utc"));
                    var dev = new LogicalDevice
                    {
                        LogicalDeviceId = lid,
                        PluginId = reader.GetString(reader.GetOrdinal("plugin_id")),
                        DeviceProfileId = reader.IsDBNull(reader.GetOrdinal("device_profile_id")) ? null : reader.GetString(reader.GetOrdinal("device_profile_id")),
                        DisplayName = reader.GetString(reader.GetOrdinal("display_name")),
                        CanonicalUid = reader.IsDBNull(reader.GetOrdinal("canonical_uid")) ? null : reader.GetString(reader.GetOrdinal("canonical_uid")),
                        SerialNumber = reader.IsDBNull(reader.GetOrdinal("serial_number")) ? null : reader.GetString(reader.GetOrdinal("serial_number")),
                        PreferredTransport = Enum.TryParse<TransportPreference>(reader.GetString(reader.GetOrdinal("preferred_transport")), true, out var pref) ? pref : TransportPreference.Auto,
                        ActiveTransport = Enum.TryParse<TransportKind>(reader.GetString(reader.GetOrdinal("active_transport")), true, out var act) ? act : TransportKind.UsbHid,
                        ActiveEndpointKey = reader.IsDBNull(reader.GetOrdinal("active_endpoint_key")) ? null : reader.GetString(reader.GetOrdinal("active_endpoint_key")),
                        Status = Enum.TryParse<DeviceStatus>(reader.GetString(reader.GetOrdinal("status")), true, out var st) ? st : DeviceStatus.Offline,
                        IsManuallyDisconnected = reader.GetInt32(reader.GetOrdinal("is_manually_disconnected")) != 0,
                        Config = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(reader.GetOrdinal("config_json")), JsonOptions) ?? new(),
                        LastTelemetry = telRaw is null ? null : JsonSerializer.Deserialize<TelemetrySnapshot>(telRaw, JsonOptions),
                        LastRefreshedUtc = refRaw is null ? null : DateTimeOffset.Parse(refRaw),
                        FirstSeenUtc = DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("first_seen_utc"))),
                        LastSeenUtc = DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("last_seen_utc"))),
                        Endpoints = epMap.TryGetValue(lid, out var eps) ? eps : [],
                    };
                    result.Add(dev);
                }
            }
            return result;
        }
    }

    public void DeleteDevice(string logicalDeviceId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (var sql in new[]
            {
                "DELETE FROM device_group_members WHERE logical_device_id = $id;",
                "DELETE FROM manual_endpoint_merges WHERE target_logical_device_id = $id;",
                "DELETE FROM devices WHERE logical_device_id = $id;",
            })
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$id", logicalDeviceId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    // -----------------------------------------------------------------------
    // Custom Device Groups & Manual Endpoint Merge Mappings
    // -----------------------------------------------------------------------

    public List<DeviceGroupRecord> LoadDeviceGroups()
    {
        lock (_sync)
        {
            var list = new List<DeviceGroupRecord>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, sort_order FROM device_groups ORDER BY sort_order ASC, created_utc ASC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new DeviceGroupRecord
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    SortOrder = reader.GetInt32(2),
                });
            }
            return list;
        }
    }

    public void UpsertDeviceGroup(DeviceGroupRecord group)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO device_groups (id, name, sort_order, created_utc)
                VALUES ($id, $name, $ord, $ts)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    sort_order = excluded.sort_order;
                """;
            cmd.Parameters.AddWithValue("$id", group.Id);
            cmd.Parameters.AddWithValue("$name", group.Name.Trim());
            cmd.Parameters.AddWithValue("$ord", group.SortOrder);
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteDeviceGroup(string groupId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM device_groups WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", groupId);
            cmd.ExecuteNonQuery();
        }
    }

    public Dictionary<string, string> LoadDeviceGroupAssignments()
    {
        lock (_sync)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT logical_device_id, group_id FROM device_group_members;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                map[reader.GetString(0)] = reader.GetString(1);
            }
            return map;
        }
    }

    public void SetDeviceGroup(string logicalDeviceId, string? groupId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            if (string.IsNullOrWhiteSpace(groupId))
            {
                cmd.CommandText = "DELETE FROM device_group_members WHERE logical_device_id = $lid;";
                cmd.Parameters.AddWithValue("$lid", logicalDeviceId);
            }
            else
            {
                cmd.CommandText = """
                    INSERT INTO device_group_members (logical_device_id, group_id, updated_utc)
                    VALUES ($lid, $gid, $ts)
                    ON CONFLICT(logical_device_id) DO UPDATE SET
                        group_id = excluded.group_id,
                        updated_utc = excluded.updated_utc;
                    """;
                cmd.Parameters.AddWithValue("$lid", logicalDeviceId);
                cmd.Parameters.AddWithValue("$gid", groupId);
                cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            }
            cmd.ExecuteNonQuery();
        }
    }

    public Dictionary<string, ManualEndpointMergeRecord> LoadManualEndpointMerges()
    {
        lock (_sync)
        {
            var map = new Dictionary<string, ManualEndpointMergeRecord>(StringComparer.OrdinalIgnoreCase);
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT endpoint_key, target_logical_device_id, original_logical_device_id, plugin_id FROM manual_endpoint_merges;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var rec = new ManualEndpointMergeRecord
                {
                    EndpointKey = reader.GetString(0),
                    TargetLogicalDeviceId = reader.GetString(1),
                    OriginalLogicalDeviceId = reader.IsDBNull(2) ? null : reader.GetString(2),
                    PluginId = reader.GetString(3),
                };
                map[rec.EndpointKey] = rec;
            }
            return map;
        }
    }

    public void UpsertManualEndpointMerge(ManualEndpointMergeRecord record)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO manual_endpoint_merges (endpoint_key, target_logical_device_id, original_logical_device_id, plugin_id, merged_utc)
                VALUES ($ek, $target, $orig, $pid, $ts)
                ON CONFLICT(endpoint_key) DO UPDATE SET
                    target_logical_device_id = excluded.target_logical_device_id,
                    original_logical_device_id = COALESCE(excluded.original_logical_device_id, manual_endpoint_merges.original_logical_device_id),
                    plugin_id = excluded.plugin_id,
                    merged_utc = excluded.merged_utc;
                """;
            cmd.Parameters.AddWithValue("$ek", record.EndpointKey);
            cmd.Parameters.AddWithValue("$target", record.TargetLogicalDeviceId);
            cmd.Parameters.AddWithValue("$orig", (object?)record.OriginalLogicalDeviceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$pid", record.PluginId);
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteManualEndpointMerge(string endpointKey)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM manual_endpoint_merges WHERE endpoint_key = $ek;";
            cmd.Parameters.AddWithValue("$ek", endpointKey);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteChannelEndpoint(string endpointKey)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM channel_endpoints WHERE endpoint_key = $ek;";
            cmd.Parameters.AddWithValue("$ek", endpointKey);
            cmd.ExecuteNonQuery();
        }
    }

    public void AddIgnoredEndpoint(string endpointKey, string? logicalDeviceId = null, string? displayName = null)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ignored_endpoints (endpoint_key, logical_device_id, display_name, ignored_utc)
                VALUES ($ek, $lid, $name, $ts)
                ON CONFLICT(endpoint_key) DO UPDATE SET
                    logical_device_id = excluded.logical_device_id,
                    display_name = excluded.display_name,
                    ignored_utc = excluded.ignored_utc;
                """;
            cmd.Parameters.AddWithValue("$ek", endpointKey);
            cmd.Parameters.AddWithValue("$lid", (object?)logicalDeviceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$name", (object?)displayName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void RemoveIgnoredEndpoint(string endpointKey)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM ignored_endpoints WHERE endpoint_key = $ek;";
            cmd.Parameters.AddWithValue("$ek", endpointKey);
            cmd.ExecuteNonQuery();
        }
    }

    public HashSet<string> GetIgnoredEndpoints()
    {
        lock (_sync)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT endpoint_key FROM ignored_endpoints;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                set.Add(reader.GetString(0));
            }
            return set;
        }
    }

    // -----------------------------------------------------------------------
    // Automation Rules & Execution History
    // -----------------------------------------------------------------------

    public void UpsertAutomationRule(AutomationRule rule)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO automation_rules (id, name, enabled, rule_json, last_triggered_utc, updated_utc)
                VALUES ($id, $name, $en, $json, $last, $upd)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    enabled = excluded.enabled,
                    rule_json = excluded.rule_json,
                    last_triggered_utc = excluded.last_triggered_utc,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$id", rule.Id);
            cmd.Parameters.AddWithValue("$name", rule.Name);
            cmd.Parameters.AddWithValue("$en", rule.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(rule, JsonOptions));
            cmd.Parameters.AddWithValue("$last", rule.LastTriggeredUtc?.ToString("O") ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$upd", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public List<AutomationRule> LoadAutomationRules()
    {
        lock (_sync)
        {
            var list = new List<AutomationRule>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT rule_json FROM automation_rules ORDER BY name;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var rule = JsonSerializer.Deserialize<AutomationRule>(reader.GetString(0), JsonOptions);
                if (rule is not null)
                {
                    list.Add(rule);
                }
            }
            return list;
        }
    }

    public void DeleteAutomationRule(string ruleId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM automation_rules WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", ruleId);
            cmd.ExecuteNonQuery();
        }
    }

    public void AppendAutomationLog(AutomationExecutionRecord record)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO automation_logs (rule_id, rule_name, trigger_device_id, summary, executed_utc)
                VALUES ($rid, $rname, $did, $sum, $ts);
                """;
            cmd.Parameters.AddWithValue("$rid", record.RuleId);
            cmd.Parameters.AddWithValue("$rname", record.RuleName);
            cmd.Parameters.AddWithValue("$did", record.TriggerDeviceId);
            cmd.Parameters.AddWithValue("$sum", record.Summary);
            cmd.Parameters.AddWithValue("$ts", record.ExecutedAtUtc.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public List<AutomationExecutionRecord> GetRecentAutomationLogs(int limit = 50)
    {
        lock (_sync)
        {
            var list = new List<AutomationExecutionRecord>();
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM automation_logs ORDER BY id DESC LIMIT $lim;";
            cmd.Parameters.AddWithValue("$lim", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AutomationExecutionRecord
                {
                    Id = reader.GetInt64(reader.GetOrdinal("id")),
                    RuleId = reader.GetString(reader.GetOrdinal("rule_id")),
                    RuleName = reader.GetString(reader.GetOrdinal("rule_name")),
                    TriggerDeviceId = reader.GetString(reader.GetOrdinal("trigger_device_id")),
                    Summary = reader.GetString(reader.GetOrdinal("summary")),
                    ExecutedAtUtc = DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("executed_utc"))),
                });
            }
            return list;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
    }
}
