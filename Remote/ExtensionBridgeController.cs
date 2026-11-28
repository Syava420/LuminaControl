using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed record AxiomBridgeStateDto(
    bool Connected,
    bool AxiomActive,
    bool TokenActive,
    bool HasPosition,
    bool SimulatorEnabled,
    double[] BuyPresets,
    int[] SellPresets,
    double FastBuyAmount,
    bool TxPending
);

public sealed record AxiomCommandAckDto(string CommandId, bool Ok, string Message);

/// <summary>
/// Координирует состояние расширения MockAxiom и пересылку торговых команд с защитой от дублей.
/// </summary>
public sealed class ExtensionBridgeController
{
    private const long StaleTimeoutMs = 40_000;
    private const int MaxCommandHistory = 128;

    private static readonly double[] DefaultBuyPresets = [0.5, 1.0, 1.5, 2.0];
    private static readonly int[] DefaultSellPresets = [10, 25, 50, 100];

    private readonly object _sync = new();
    private readonly Queue<string> _commandOrder = new();
    private readonly HashSet<string> _recentCommandIds = new(StringComparer.Ordinal);

    private Guid _activeSessionId;
    private Func<string, CancellationToken, Task>? _sendJsonAsync;
    private long _lastSeenTickMs;

    private bool _axiomActive;
    private bool _tokenActive;
    private bool _hasPosition;
    private bool _simulatorEnabled = true;
    private double[] _buyPresets = [.. DefaultBuyPresets];
    private int[] _sellPresets = [.. DefaultSellPresets];
    private double _fastBuyAmount = 0.1;
    private bool _txPending;

    public void SetSession(Guid sessionId, Func<string, CancellationToken, Task> sendJsonAsync)
    {
        lock (_sync)
        {
            _activeSessionId = sessionId;
            _sendJsonAsync = sendJsonAsync;
            _lastSeenTickMs = Environment.TickCount64;
        }
    }

    public bool ClearSession(Guid sessionId)
    {
        lock (_sync)
        {
            if (_activeSessionId != sessionId)
                return false;

            _activeSessionId = Guid.Empty;
            _sendJsonAsync = null;
            _axiomActive = false;
            _tokenActive = false;
            _hasPosition = false;
            _txPending = false;
            return true;
        }
    }

    public void Shutdown()
    {
        lock (_sync)
        {
            _activeSessionId = Guid.Empty;
            _sendJsonAsync = null;
            _axiomActive = false;
            _tokenActive = false;
            _hasPosition = false;
            _txPending = false;
        }
    }

    public void TouchHeartbeat(Guid sessionId)
    {
        lock (_sync)
        {
            if (_activeSessionId == sessionId)
                _lastSeenTickMs = Environment.TickCount64;
        }
    }

    public AxiomBridgeStateDto UpdateState(Guid sessionId, JsonElement root)
    {
        lock (_sync)
        {
            if (_activeSessionId == sessionId)
                _lastSeenTickMs = Environment.TickCount64;

            if (TryGetBool(root, "axiomActive", out bool active))
                _axiomActive = active;
            if (TryGetBool(root, "tokenActive", out bool tokenActive))
                _tokenActive = tokenActive;
            if (TryGetBool(root, "hasPosition", out bool hasPosition))
                _hasPosition = hasPosition;
            if (TryGetBool(root, "simulatorEnabled", out bool simEnabled))
                _simulatorEnabled = simEnabled;
            if (TryGetBool(root, "txPending", out bool txPending))
                _txPending = txPending;

            if (root.TryGetProperty("buyPresets", out var buyEl) && buyEl.ValueKind == JsonValueKind.Array)
                _buyPresets = ParseBuyPresets(buyEl, _buyPresets);

            if (root.TryGetProperty("sellPresets", out var sellEl) && sellEl.ValueKind == JsonValueKind.Array)
                _sellPresets = ParseSellPresets(sellEl, _sellPresets);

            if (TryGetDouble(root, "fastBuyAmount", out double fastBuy) && fastBuy > 0 && fastBuy <= 1000)
                _fastBuyAmount = Math.Round(fastBuy, 4);

            return BuildSnapshotUnsafe();
        }
    }

    public AxiomBridgeStateDto GetState()
    {
        lock (_sync)
        {
            return BuildSnapshotUnsafe();
        }
    }

    public async Task<(bool Valid, bool Dispatched, AxiomCommandAckDto? ImmediateAck)> TryDispatchCommandAsync(
        JsonElement root,
        CancellationToken ct)
    {
        string action = GetString(root, "action").Trim().ToLowerInvariant();
        string commandId = GetString(root, "commandId").Trim();
        if (string.IsNullOrEmpty(commandId))
            commandId = Guid.NewGuid().ToString("N");

        object? outboundPayload;
        switch (action)
        {
            case "buy":
            {
                if (!TryGetDouble(root, "amountSol", out double amountSol) || amountSol <= 0 || amountSol > 1000)
                    return (false, false, new AxiomCommandAckDto(commandId, false, "Укажи корректную сумму SOL."));
                outboundPayload = new { type = "ext_command", commandId, action, amountSol = Math.Round(amountSol, 4) };
                break;
            }
            case "sell":
            {
                if (!TryGetDouble(root, "percent", out double percent) || percent <= 0 || percent > 1.0)
                    return (false, false, new AxiomCommandAckDto(commandId, false, "Укажи процент продажи (1–100%)."));
                outboundPayload = new { type = "ext_command", commandId, action, percent };
                break;
            }
            case "sell_init":
            case "pulse":
                outboundPayload = new { type = "ext_command", commandId, action };
                break;
            case "set_buy_presets":
            {
                if (!root.TryGetProperty("presets", out var presetsEl) || presetsEl.ValueKind != JsonValueKind.Array)
                    return (false, false, new AxiomCommandAckDto(commandId, false, "Передай 4 суммы покупки (SOL)."));

                double[] parsed = ParseBuyPresets(presetsEl, []);
                if (parsed.Length != 4)
                    return (false, false, new AxiomCommandAckDto(commandId, false, "Нужно 4 положительных значения SOL."));

                outboundPayload = new { type = "ext_command", commandId, action, presets = parsed };
                break;
            }
            default:
                return (false, false, new AxiomCommandAckDto(commandId, false, "Неизвестная команда."));
        }

        Func<string, CancellationToken, Task>? sender;
        lock (_sync)
        {
            if (!_recentCommandIds.Add(commandId))
                return (true, false, new AxiomCommandAckDto(commandId, true, string.Empty));

            _commandOrder.Enqueue(commandId);
            while (_commandOrder.Count > MaxCommandHistory)
            {
                string oldest = _commandOrder.Dequeue();
                _recentCommandIds.Remove(oldest);
            }

            if (!IsSessionAliveUnsafe())
                return (true, false, new AxiomCommandAckDto(commandId, false, "Расширение MockAxiom не подключено"));

            sender = _sendJsonAsync;
        }

        if (sender == null)
            return (true, false, new AxiomCommandAckDto(commandId, false, "Расширение MockAxiom не подключено"));

        try
        {
            string json = JsonSerializer.Serialize(outboundPayload, HttpHelper.JsonOptions);
            await sender(json, ct).ConfigureAwait(false);
            return (true, true, null);
        }
        catch
        {
            return (true, false, new AxiomCommandAckDto(commandId, false, "Не удалось доставить команду в браузер"));
        }
    }

    public static AxiomCommandAckDto ParseAck(JsonElement root)
    {
        string commandId = GetString(root, "commandId");
        bool ok = TryGetBool(root, "ok", out bool okVal) && okVal;
        string msg = GetString(root, "message");
        return new AxiomCommandAckDto(commandId, ok, msg);
    }

    private AxiomBridgeStateDto BuildSnapshotUnsafe()
    {
        bool connected = IsSessionAliveUnsafe();
        return new AxiomBridgeStateDto(
            connected,
            connected && _axiomActive,
            connected && _axiomActive && _tokenActive,
            connected && _axiomActive && _tokenActive && _hasPosition,
            _simulatorEnabled,
            [.. _buyPresets],
            [.. _sellPresets],
            _fastBuyAmount,
            connected && _txPending
        );
    }

    private bool IsSessionAliveUnsafe()
    {
        if (_activeSessionId == Guid.Empty || _sendJsonAsync == null)
            return false;
        return Environment.TickCount64 - _lastSeenTickMs <= StaleTimeoutMs;
    }

    private static double[] ParseBuyPresets(JsonElement arr, double[] fallback)
    {
        var list = new List<double>(4);
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (TryParseNumber(item, out double num) && num > 0 && num <= 1000)
                list.Add(Math.Round(num, 4));
            if (list.Count == 4)
                break;
        }
        return list.Count == 4 ? list.ToArray() : fallback;
    }

    private static int[] ParseSellPresets(JsonElement arr, int[] fallback)
    {
        var list = new List<int>(4);
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (TryParseNumber(item, out double num))
            {
                int pct = (int)Math.Round(num);
                if (pct is >= 1 and <= 100)
                    list.Add(pct);
            }
            if (list.Count == 4)
                break;
        }
        return list.Count == 4 ? list.ToArray() : fallback;
    }

    private static bool TryParseNumber(JsonElement el, out double value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out value) && !double.IsNaN(value) && !double.IsInfinity(value))
            return true;
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            !double.IsNaN(value) && !double.IsInfinity(value))
            return true;
        value = 0;
        return false;
    }

    private static string GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static bool TryGetBool(JsonElement el, string prop, out bool value)
    {
        if (el.TryGetProperty(prop, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
        {
            value = v.GetBoolean();
            return true;
        }
        value = false;
        return false;
    }

    private static bool TryGetDouble(JsonElement el, string prop, out double value)
    {
        if (el.TryGetProperty(prop, out var v))
            return TryParseNumber(v, out value);
        value = 0;
        return false;
    }
}
