using System.Globalization;
using ATC.Sdk.Adapters;

namespace ATC.App.ViewModels;

public sealed record PluginWindowItemViewModel(
    string PluginId,
    string WindowId,
    string Title,
    string Description,
    RelayCommand OpenCommand);

/// <summary>
/// Editable row for INPHIC 18-slot mouse buttons or LANGTU-L1 keyboard remaps &amp; macros.
/// </summary>
public sealed class KeymapBindingViewModel : ObservableObject
{
    private string _keyId;
    private string _actionType;
    private string _value;
    private int _repeatTimes = 1;
    private string _macroStepsText = "A:20, B:30, Enter:20";

    public string KeyId { get => _keyId; set => SetField(ref _keyId, value); }

    public string ActionType
    {
        get => _actionType;
        set
        {
            if (SetField(ref _actionType, value))
            {
                OnPropertyChanged(nameof(IsMacro));
                OnPropertyChanged(nameof(IsNotMacro));
            }
        }
    }

    public string Value { get => _value; set => SetField(ref _value, value); }
    public int RepeatTimes { get => _repeatTimes; set => SetField(ref _repeatTimes, Math.Clamp(value, 1, 255)); }
    public string MacroStepsText { get => _macroStepsText; set => SetField(ref _macroStepsText, value); }

    public bool IsMacro => string.Equals(ActionType, "macro", StringComparison.OrdinalIgnoreCase);
    public bool IsNotMacro => !IsMacro;

    public List<string> AvailableKeyIds { get; }
    public List<string> AvailableActionTypes { get; }
    public RelayCommand RemoveCommand { get; }

    public KeymapBindingViewModel(
        string keyId,
        string actionType,
        string value,
        List<string> availableKeyIds,
        List<string> availableActionTypes,
        Action<KeymapBindingViewModel> onRemove,
        int repeatTimes = 1,
        string? macroStepsText = null)
    {
        _keyId = keyId;
        _actionType = actionType;
        _value = value;
        _repeatTimes = Math.Clamp(repeatTimes, 1, 255);
        if (!string.IsNullOrWhiteSpace(macroStepsText))
        {
            _macroStepsText = macroStepsText;
        }
        AvailableKeyIds = availableKeyIds;
        AvailableActionTypes = availableActionTypes;
        RemoveCommand = new RelayCommand(() => onRemove(this));
    }

    public static List<Dictionary<string, object>> ParseMacroSteps(string? stepsText)
    {
        var steps = new List<Dictionary<string, object>>();
        if (string.IsNullOrWhiteSpace(stepsText)) return steps;

        var tokens = stepsText.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            var parts = token.Split(':', StringSplitOptions.TrimEntries);
            var key = parts[0];
            if (string.IsNullOrWhiteSpace(key)) continue;

            int delayMs = 20;
            if (parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDelay))
            {
                delayMs = Math.Clamp(parsedDelay, 0, 10000);
            }

            steps.Add(new Dictionary<string, object>
            {
                ["key"] = key,
                ["delay_ms"] = delayMs,
            });
        }
        return steps;
    }

    public Dictionary<string, object?> ToPayloadEntry()
    {
        if (IsMacro)
        {
            return new Dictionary<string, object?>
            {
                ["key_id"] = KeyId.Trim(),
                ["action_type"] = "macro",
                ["repeat_times"] = RepeatTimes,
                ["value"] = ParseMacroSteps(MacroStepsText),
            };
        }

        return new Dictionary<string, object?>
        {
            ["key_id"] = KeyId.Trim(),
            ["action_type"] = ActionType.Trim().ToLowerInvariant(),
            ["value"] = Value.Trim(),
        };
    }

    public static Dictionary<string, object?> BuildKeymapCommandPayload(
        IEnumerable<KeymapBindingViewModel> rows,
        int activeLayer = 0)
    {
        var list = rows.Select(r => r.ToPayloadEntry()).ToList();
        return new Dictionary<string, object?>
        {
            ["active_layer"] = activeLayer,
            ["bindings"] = list,
        };
    }

    public static (List<string> KeyIds, List<string> ActionTypes, List<(string Key, string Action, string Val)> Presets) GetPresetsForPlugin(string pluginId)
    {
        if (pluginId.Equals("langtu.l1", StringComparison.OrdinalIgnoreCase))
        {
            var keys = new List<string>
            {
                "Esc", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
                "Q", "W", "E", "R", "T", "A", "S", "D", "F", "Space", "Enter",
            };
            var actions = new List<string> { "keycode", "disabled", "macro" };
            var presets = new List<(string, string, string)>
            {
                ("F1", "keycode", "F1"),
                ("Q", "macro", ""),
            };
            return (keys, actions, presets);
        }

        // Default: INPHIC 18-slot mouse buttons
        var mouseKeys = new List<string>
        {
            "BTN_LEFT", "BTN_RIGHT", "BTN_MIDDLE", "BTN_DPI", "BTN_DPI_UP", "BTN_DPI_DOWN",
            "BTN_BACKWARD", "BTN_FORWARD", "BTN_PROFILE", "SCROLL_UP", "SCROLL_DOWN",
        };
        var mouseActions = new List<string> { "mouse", "media", "keycode", "disabled" };
        var mousePresets = new List<(string, string, string)>
        {
            ("BTN_LEFT", "mouse", "left_click"),
            ("BTN_RIGHT", "mouse", "right_click"),
            ("BTN_MIDDLE", "mouse", "middle"),
            ("BTN_DPI", "mouse", "dpi_cycle"),
            ("BTN_BACKWARD", "mouse", "backward"),
            ("BTN_FORWARD", "mouse", "forward"),
        };
        return (mouseKeys, mouseActions, mousePresets);
    }
}
