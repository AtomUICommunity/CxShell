using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CxShell.Services.Agent;

/// <summary>
/// Stable result contract shared by Agent tools. Tool-specific fields remain
/// at the JSON root so existing consumers can keep reading their specialized
/// payloads, while the common fields make success and retry decisions safe.
/// </summary>
public sealed record AgentToolResultEnvelope
{
    public bool Success { get; init; }
    public string Status { get; init; } = string.Empty;
    public string ExecutionState { get; init; } = string.Empty;
    public bool OutcomeCertain { get; init; }
    public bool RemoteCompletionConfirmed { get; init; }
    public string ErrorType { get; init; } = nameof(AgentCommandErrorType.None);
    public string Message { get; init; } = string.Empty;
    public string? Output { get; init; }
    public string? Error { get; init; }
    public int? ExitCode { get; init; }
    public long DurationMs { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public string Risk { get; init; } = nameof(AgentCommandRisk.ReadOnly);
    public bool ApprovalRequired { get; init; }
    public bool TimedOut { get; init; }
    public AgentCommandVerification Verification { get; init; } =
        new(AgentCommandVerificationState.Unknown, "The tool result requires additional verification.", false, null);
    public bool RetrySafe { get; init; }

    public static AgentToolResultEnvelope FromCommand(
        AgentCommandResult result,
        string sessionId,
        string? output = null,
        string? error = null,
        string? message = null,
        long? durationMs = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new()
        {
            Success = result.IsSuccess,
            Status = result.Status.ToString(),
            ExecutionState = result.ExecutionState.ToString(),
            OutcomeCertain = result.IsOutcomeCertain,
            RemoteCompletionConfirmed = result.RemoteCompletionConfirmed,
            ErrorType = result.ErrorType.ToString(),
            Message = message ?? result.Message,
            Output = output,
            Error = error,
            ExitCode = result.ExitCode,
            DurationMs = durationMs ?? result.DurationMs,
            RequestId = result.RequestId.ToString("D"),
            SessionId = sessionId,
            Risk = result.Risk.ToString(),
            ApprovalRequired = result.ApprovalRequired,
            TimedOut = result.TimedOut,
            Verification = AgentCommandVerificationService.Evaluate(result),
            RetrySafe = result.IsRetrySafe
        };
    }

    public static string Serialize(
        AgentToolResultEnvelope result,
        params (string Name, object? Value)[] toolSpecificFields)
    {
        ArgumentNullException.ThrowIfNull(result);

        var node = JsonSerializer.SerializeToNode(result, AppCamelCaseJsonContext.Default.AgentToolResultEnvelope) as JsonObject
            ?? new JsonObject();
        foreach (var (name, value) in toolSpecificFields)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            node[name] = SerializeValueToNode(value);
        }

        return node.ToJsonString(AppJsonOptions.CamelCase);
    }

    /// <summary>
    /// Adds the common contract to an older or tool-specific JSON payload.
    /// Existing root fields win, which keeps specialized consumers compatible.
    /// </summary>
    public static string Merge(
        string content,
        bool success,
        string sessionId,
        long durationMs)
    {
        JsonObject node;
        var parsedObject = true;
        try
        {
            node = JsonNode.Parse(content) as JsonObject ?? new JsonObject();
            parsedObject = node.Count > 0 || string.IsNullOrWhiteSpace(content);
        }
        catch (JsonException)
        {
            node = new JsonObject();
            parsedObject = false;
        }

        SetIfMissing(node, "success", success);
        var existingStatus = ReadString(node, "status");
        if (string.IsNullOrWhiteSpace(existingStatus) ||
            existingStatus.Equals("Sent", StringComparison.OrdinalIgnoreCase) ||
            existingStatus.Equals("Failed", StringComparison.OrdinalIgnoreCase))
        {
            SetOrReplace(node, "status", success ? "completed" : "failed");
        }
        SetIfMissing(node, "executionState", success ? "Completed" : "Failed");
        SetIfMissing(node, "outcomeCertain", success);
        SetIfMissing(node, "remoteCompletionConfirmed", false);
        SetIfMissing(node, "errorType", success ? nameof(AgentCommandErrorType.None) : nameof(AgentCommandErrorType.Unknown));
        var message = success ? "The tool call completed." : ExtractMessage(content);
        SetIfMissing(node, "message", message);
        if (!parsedObject && !string.IsNullOrWhiteSpace(content))
            SetIfMissing(node, "error", content);
        SetIfMissing(node, "durationMs", Math.Max(0, durationMs));
        SetIfMissing(node, "sessionId", sessionId);
        SetIfMissing(node, "requestId", string.Empty);
        SetIfMissing(node, "risk", nameof(AgentCommandRisk.ReadOnly));
        SetIfMissing(node, "approvalRequired", false);
        SetIfMissing(node, "timedOut", false);
        SetIfMissing(node, "exitCode", null);
        SetIfMissing(node, "output", null);
        SetIfMissing(node, "error", null);
        // A generic tool failure is not automatically safe to repeat. Tools that
        // can prove idempotency must opt in by returning retrySafe explicitly.
        SetIfMissing(node, "retrySafe", false);
        if (!node.ContainsKey("verification"))
        {
            node["verification"] = JsonSerializer.SerializeToNode(
                new AgentCommandVerification(
                    success ? AgentCommandVerificationState.Unknown : AgentCommandVerificationState.Failed,
                    success
                        ? "The tool call completed; remote completion was not confirmed."
                        : "The tool call failed.",
                    false,
                    null),
                AppCamelCaseJsonContext.Default.AgentCommandVerification);
        }

        return node.ToJsonString(AppJsonOptions.CamelCase);
    }

    private static void SetIfMissing(JsonObject node, string name, object? value)
    {
        if (!node.ContainsKey(name))
            node[name] = SerializeValueToNode(value);
    }

    private static void SetOrReplace(JsonObject node, string name, object? value)
        => node[name] = SerializeValueToNode(value);

    private static JsonNode? SerializeValueToNode(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonNode node:
                return node.DeepClone();
            case JsonElement element:
                return JsonSerializer.SerializeToNode(element, AppCamelCaseJsonContext.Default.JsonElement);
            case bool b:
                return JsonValue.Create(b);
            case string s:
                return JsonValue.Create(s);
            case int i:
                return JsonValue.Create(i);
            case long l:
                return JsonValue.Create(l);
            case uint u:
                return JsonValue.Create(u);
            case ulong ul:
                return JsonValue.Create(ul);
            case double d:
                return JsonValue.Create(d);
            case float f:
                return JsonValue.Create(f);
            case decimal dec:
                return JsonValue.Create(dec);
            case DateTimeOffset dto:
                return JsonValue.Create(dto);
            case DateTime dt:
                return JsonValue.Create(dt);
            case Guid g:
                return JsonValue.Create(g);
            case IEnumerable<string> strings:
            {
                var array = new JsonArray();
                foreach (var item in strings)
                    array.Add((JsonNode?)JsonValue.Create(item));
                return array;
            }
            default:
                return JsonSerializer.SerializeToNode(value, AppJsonOptions.ResolveCamelCaseTypeInfo(value.GetType()));
        }
    }

    private static string? ReadString(JsonObject node, string name)
        => node[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : null;

    private static string ExtractMessage(string content)
    {
        try
        {
            var node = JsonNode.Parse(content) as JsonObject;
            return node?["message"]?.GetValue<string>() ?? "The tool call failed.";
        }
        catch (JsonException)
        {
            return string.IsNullOrWhiteSpace(content) ? "The tool call failed." : content;
        }
    }
}
