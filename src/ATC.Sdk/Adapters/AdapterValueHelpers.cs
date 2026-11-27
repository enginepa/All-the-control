using System.Globalization;
using System.Text.Json;

namespace ATC.Sdk.Adapters;

/// <summary>
/// Shared typed extraction, clamping, payload flattening, and CRC helpers for hardware plugins.
/// Handles both native CLR primitives and System.Text.Json <see cref="JsonElement"/> boxes uniformly.
/// </summary>
public static class AdapterValueHelpers
{
    public static int ClampInt(object? value, int min, int max, int fallback)
    {
        if (!TryGetInt(value, out var parsed))
        {
            return fallback;
        }
        return Math.Clamp(parsed, min, max);
    }

    public static double ClampDouble(object? value, double min, double max, double fallback)
    {
        if (!TryGetDouble(value, out var parsed))
        {
            return fallback;
        }
        return Math.Clamp(parsed, min, max);
    }

    public static bool TryGetInt(object? value, out int result)
    {
        switch (value)
        {
            case null:
                result = 0;
                return false;
            case int i:
                result = i;
                return true;
            case long l:
                result = (int)Math.Clamp(l, int.MinValue, int.MaxValue);
                return true;
            case short s:
                result = s;
                return true;
            case byte b:
                result = b;
                return true;
            case uint u:
                result = (int)Math.Min(u, int.MaxValue);
                return true;
            case double d when double.IsFinite(d):
                result = (int)Math.Round(d);
                return true;
            case float f when float.IsFinite(f):
                result = (int)Math.Round(f);
                return true;
            case bool bo:
                result = bo ? 1 : 0;
                return true;
            case JsonElement el:
                return TryGetIntFromJsonElement(el, out result);
            default:
                return TryParseFlexibleInt(value.ToString(), out result);
        }
    }

    public static bool TryGetDouble(object? value, out double result)
    {
        switch (value)
        {
            case null:
                result = 0;
                return false;
            case double d when double.IsFinite(d):
                result = d;
                return true;
            case float f when float.IsFinite(f):
                result = f;
                return true;
            case int i:
                result = i;
                return true;
            case long l:
                result = l;
                return true;
            case decimal dec:
                result = (double)dec;
                return true;
            case JsonElement el when el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var jd):
                result = jd;
                return true;
            case JsonElement el when el.ValueKind == JsonValueKind.String:
                return double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
            default:
                return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
        }
    }

    public static bool TryGetBool(object? value, out bool result)
    {
        switch (value)
        {
            case null:
                result = false;
                return false;
            case bool b:
                result = b;
                return true;
            case int i:
                result = i != 0;
                return true;
            case long l:
                result = l != 0;
                return true;
            case JsonElement el when el.ValueKind is JsonValueKind.True or JsonValueKind.False:
                result = el.GetBoolean();
                return true;
            case JsonElement el when el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n):
                result = n != 0;
                return true;
            case JsonElement el when el.ValueKind == JsonValueKind.String:
                return TryParseBoolString(el.GetString(), out result);
            default:
                return TryParseBoolString(value.ToString(), out result);
        }
    }

    public static string? TryGetString(object? value) => value switch
    {
        null => null,
        string s => s,
        JsonElement el when el.ValueKind == JsonValueKind.String => el.GetString(),
        JsonElement el when el.ValueKind == JsonValueKind.Null => null,
        _ => value.ToString(),
    };

    public static Dictionary<string, object?> FlattenSwitchPayload(IReadOnlyDictionary<string, object?> payload)
    {
        IReadOnlyDictionary<string, object?> source = payload;
        if (payload.TryGetValue("switches", out var swObj))
        {
            if (swObj is Dictionary<string, object?> dict)
            {
                source = dict;
            }
            else if (swObj is JsonElement el && el.ValueKind == JsonValueKind.Object)
            {
                var unwrapped = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in el.EnumerateObject())
                {
                    unwrapped[prop.Name] = UnwrapValue(prop.Value);
                }
                return unwrapped;
            }
        }

        var flat = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in source)
        {
            flat[kv.Key] = UnwrapValue(kv.Value);
        }
        return flat;
    }

    public static object? UnwrapValue(object? raw)
    {
        if (raw is Dictionary<string, object?> d && d.TryGetValue("value", out var inner))
        {
            return inner;
        }
        if (raw is JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("value", out var valProp))
            {
                return ConvertJsonElement(valProp);
            }
            return ConvertJsonElement(el);
        }
        return raw;
    }

    public static object? ConvertJsonElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when el.TryGetInt64(out var i) => i,
        JsonValueKind.Number when el.TryGetDouble(out var d) => d,
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => el,
    };

    public static bool TryParseRgbHex(string? hex, out (byte R, byte G, byte B) rgb)
    {
        rgb = default;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6)
        {
            return false;
        }
        if (byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            rgb = (r, g, b);
            return true;
        }
        return false;
    }

    public static byte ComputeCrc8Smbus(ReadOnlySpan<byte> data)
    {
        byte crc = 0;
        foreach (var b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
            }
        }
        return crc;
    }

    public static ushort ComputeCrc16Arc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
        }
        return crc;
    }

    private static bool TryGetIntFromJsonElement(JsonElement el, out int result)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Number when el.TryGetInt32(out result):
                return true;
            case JsonValueKind.Number when el.TryGetDouble(out var d) && double.IsFinite(d):
                result = (int)Math.Round(d);
                return true;
            case JsonValueKind.True:
                result = 1;
                return true;
            case JsonValueKind.False:
                result = 0;
                return true;
            case JsonValueKind.String:
                return TryParseFlexibleInt(el.GetString(), out result);
            default:
                result = 0;
                return false;
        }
    }

    private static bool TryParseFlexibleInt(string? raw, out int result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }
        var text = raw.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result);
        }
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
        {
            result = (int)Math.Round(d);
            return true;
        }
        return false;
    }

    private static bool TryParseBoolString(string? raw, out bool result)
    {
        result = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }
        var t = raw.Trim();
        if (bool.TryParse(t, out result))
        {
            return true;
        }
        if (t == "1") { result = true; return true; }
        if (t == "0") { result = false; return true; }
        return false;
    }
}
