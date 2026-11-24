using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CxShell.Models;
using CxShell.Services;

namespace CxShell.Services.Agent;

/// <summary>
/// Minimal non-streaming OpenAI Chat Completions client. It is intentionally
/// provider-neutral and covers Routin AI's OpenAI-compatible Plan endpoint.
/// </summary>
public sealed class OpenAiCompatibleAgentModelClient : IAgentModelClient, IAgentStreamingModelClient
{
    private const int MaximumMessages = 100;
    private const int MaximumMessageCharacters = 128 * 1024;
    private const int MaximumResponseCharacters = 512 * 1024;
    private const int MaximumRequestBytes = 12 * 1024 * 1024;
    private const int MaximumToolCalls = AgentRunCoordinator.MaximumToolCallsPerRun;
    private static readonly HttpClient SharedHttpClient = new();
    private readonly HttpClient _httpClient;

    public OpenAiCompatibleAgentModelClient(
        HttpClient? httpClient = null,
        Func<ProxySettings?>? globalProxyProvider = null)
    {
        _httpClient = httpClient ?? (globalProxyProvider == null
            ? SharedHttpClient
            : NetworkProxyHttpClientFactory.Create(globalProxyProvider));
    }

    public async Task<AgentModelResponse> CompleteAsync(
        AgentProviderSettings provider,
        AgentModelRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(request);

        ValidateRequest(provider, request);

        if (AgentProviderConfiguration.IsAnthropicProvider(provider))
        {
            return await CompleteAnthropicAsync(provider, request, cancellationToken)
                .ConfigureAwait(false);
        }

        if (AgentProviderConfiguration.IsResponsesProvider(provider, request.Model))
        {
            return await CompleteResponsesAsync(provider, request, cancellationToken)
                .ConfigureAwait(false);
        }

        var body = BuildChatRequestBody(provider, request, stream: false);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            AgentProviderConfiguration.BuildChatCompletionsUri(provider));
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var apiKey = AgentProviderConfiguration.GetApiKey(provider);
        if (!string.IsNullOrEmpty(apiKey))
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        httpRequest.Content = new StringContent(
            SerializeRequest(body),
            Encoding.UTF8,
            "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(provider.RequestTimeoutSeconds));
        try
        {
            using var response = await _httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            var responseText = await ReadResponseTextAsync(response, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw AgentProviderException.FromStatusCode(
                    (int)response.StatusCode,
                    httpRequest.RequestUri?.ToString(),
                    GetRetryAfter(response));

            return ParseChatResponse(responseText, provider);
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw AgentProviderException.Timeout(httpRequest.RequestUri?.ToString(), exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw AgentProviderException.Protocol(
                "Provider returned invalid UTF-8 response data.",
                exception);
        }
        catch (HttpRequestException exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (exception.StatusCode is { } statusCode)
                throw AgentProviderException.FromStatusCode(
                    (int)statusCode,
                    httpRequest.RequestUri?.ToString());
            throw AgentProviderException.Network(exception, httpRequest.RequestUri?.ToString());
        }
    }

    public Task<AgentModelResponse> CompleteStreamingAsync(
        AgentProviderSettings provider,
        AgentModelRequest request,
        Action<AgentModelStreamChunk> onChunk,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onChunk);
        ValidateRequest(provider, request);

        if (AgentProviderConfiguration.IsAnthropicProvider(provider))
        {
            return CompleteAnthropicStreamingAsync(provider, request, onChunk, cancellationToken);
        }

        return AgentProviderConfiguration.IsResponsesProvider(provider, request.Model)
            ? CompleteResponsesStreamingAsync(provider, request, onChunk, cancellationToken)
            : CompleteChatStreamingAsync(provider, request, onChunk, cancellationToken);
    }

    private async Task<AgentModelResponse> CompleteChatStreamingAsync(
        AgentProviderSettings provider,
        AgentModelRequest request,
        Action<AgentModelStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var body = BuildChatRequestBody(provider, request, stream: true);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            AgentProviderConfiguration.BuildChatCompletionsUri(provider));
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var apiKey = AgentProviderConfiguration.GetApiKey(provider);
        if (!string.IsNullOrEmpty(apiKey))
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        httpRequest.Content = new StringContent(
            SerializeRequest(body),
            Encoding.UTF8,
            "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(provider.RequestTimeoutSeconds));
        try
        {
            using var response = await _httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _ = await ReadResponseTextAsync(response, timeout.Token).ConfigureAwait(false);
                throw AgentProviderException.FromStatusCode(
                    (int)response.StatusCode,
                    httpRequest.RequestUri?.ToString(),
                    GetRetryAfter(response));
            }

            return await ReadChatStreamAsync(
                    response,
                    provider,
                    onChunk,
                    timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw AgentProviderException.Timeout(httpRequest.RequestUri?.ToString(), exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw AgentProviderException.Protocol(
                "Provider returned invalid UTF-8 streaming data.",
                exception);
        }
        catch (HttpRequestException exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (exception.StatusCode is { } statusCode)
                throw AgentProviderException.FromStatusCode(
                    (int)statusCode,
                    httpRequest.RequestUri?.ToString());
            throw AgentProviderException.Network(exception, httpRequest.RequestUri?.ToString());
        }
        catch (AgentProviderException)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw AgentProviderException.Protocol(
                "Provider returned an invalid streaming Chat Completions response.",
                exception);
        }
    }

    private async Task<AgentModelResponse> CompleteResponsesStreamingAsync(
        AgentProviderSettings provider,
        AgentModelRequest request,
        Action<AgentModelStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var body = BuildResponsesRequestBody(provider, request, stream: true);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            AgentProviderConfiguration.BuildResponsesUri(provider));
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var apiKey = AgentProviderConfiguration.GetApiKey(provider);
        if (!string.IsNullOrEmpty(apiKey))
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        httpRequest.Content = new StringContent(
            SerializeRequest(body),
            Encoding.UTF8,
            "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(provider.RequestTimeoutSeconds));
        try
        {
            using var response = await _httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _ = await ReadResponseTextAsync(response, timeout.Token).ConfigureAwait(false);
                throw AgentProviderException.FromStatusCode(
                    (int)response.StatusCode,
                    httpRequest.RequestUri?.ToString(),
                    GetRetryAfter(response));
            }

            return await ReadResponsesStreamAsync(
                    response,
                    provider,
                    onChunk,
                    timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw AgentProviderException.Timeout(httpRequest.RequestUri?.ToString(), exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw AgentProviderException.Protocol(
                "Provider returned invalid UTF-8 streaming data.",
                exception);
        }
        catch (HttpRequestException exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (exception.StatusCode is { } statusCode)
                throw AgentProviderException.FromStatusCode(
                    (int)statusCode,
                    httpRequest.RequestUri?.ToString());
            throw AgentProviderException.Network(exception, httpRequest.RequestUri?.ToString());
        }
        catch (AgentProviderException)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw AgentProviderException.Protocol(
                "Provider returned an invalid streaming Responses API response.",
                exception);
        }
    }

    private static async Task<AgentModelResponse> ReadChatStreamAsync(
        HttpResponseMessage response,
        AgentProviderSettings provider,
        Action<AgentModelStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 16 * 1024);
        var text = new StringBuilder();
        var toolBuffers = new Dictionary<int, StreamingToolCallBuffer>();
        var rawResponse = new StringBuilder();
        var dataBuilder = new StringBuilder();
        var sawSsePayload = false;
        var model = AgentProviderConfiguration.GetEffectiveModelId(provider);
        int? inputTokens = null;
        int? outputTokens = null;
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            if (line.Length == 0)
            {
                if (dataBuilder.Length > 0)
                {
                    if (ProcessChatStreamData(
                            dataBuilder.ToString(),
                            toolBuffers,
                            text,
                            ref model,
                            ref inputTokens,
                            ref outputTokens,
                            onChunk))
                    {
                        break;
                    }

                    dataBuilder.Clear();
                }

                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (dataBuilder.Length > 0)
                    dataBuilder.Append('\n');
                dataBuilder.Append(line[5..].TrimStart());
                sawSsePayload = true;
                continue;
            }

            if (!sawSsePayload && !line.StartsWith("event:", StringComparison.Ordinal))
            {
                if (rawResponse.Length > 0)
                    rawResponse.Append('\n');
                rawResponse.Append(line);
            }
        }

        if (dataBuilder.Length > 0)
            ProcessChatStreamData(
                dataBuilder.ToString(),
                toolBuffers,
                text,
                ref model,
                ref inputTokens,
                ref outputTokens,
                onChunk);

        if (!sawSsePayload && rawResponse.Length > 0)
        {
            var responseText = ParseChatResponse(rawResponse.ToString(), provider);
            if (!string.IsNullOrEmpty(responseText.Text))
                onChunk(new AgentModelStreamChunk(responseText.Text));
            return responseText;
        }

        var toolCalls = toolBuffers.Values
            .OrderBy(buffer => buffer.Index)
            .Where(buffer => !string.IsNullOrWhiteSpace(buffer.Id) ||
                             !string.IsNullOrWhiteSpace(buffer.Name) ||
                             buffer.Arguments.Length > 0)
            .Select(buffer => CreateValidatedToolCall(
                buffer.Id,
                buffer.Name,
                buffer.Arguments.ToString()))
            .ToArray();
        return new AgentModelResponse(
            text.ToString(),
            model,
            provider.BuiltinId,
            inputTokens,
            outputTokens,
            toolCalls.Length == 0 ? null : toolCalls);
    }

    private async Task<AgentModelResponse> CompleteAnthropicAsync(
        AgentProviderSettings provider,
        AgentModelRequest request,
        CancellationToken cancellationToken)
    {
        var body = BuildAnthropicRequestBody(provider, request, stream: false);
        using var httpRequest = CreateAnthropicRequest(provider, body, "application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(provider.RequestTimeoutSeconds));
        try
        {
            using var response = await _httpClient.SendAsync(
                    httpRequest,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token)
                .ConfigureAwait(false);
            var responseText = await ReadResponseTextAsync(response, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw AgentProviderException.FromStatusCode(
                    (int)response.StatusCode,
                    httpRequest.RequestUri?.ToString(),
                    GetRetryAfter(response));
            }

            return ParseAnthropicResponse(responseText, provider);
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw AgentProviderException.Timeout(httpRequest.RequestUri?.ToString(), exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw AgentProviderException.Protocol(
                "Provider returned invalid UTF-8 response data.",
                exception);
        }
        catch (HttpRequestException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw AgentProviderException.Network(exception, httpRequest.RequestUri?.ToString());
        }
    }

    private async Task<AgentModelResponse> CompleteAnthropicStreamingAsync(
        AgentProviderSettings provider,
        AgentModelRequest request,
        Action<AgentModelStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var body = BuildAnthropicRequestBody(provider, request, stream: true);
        using var httpRequest = CreateAnthropicRequest(provider, body, "text/event-stream");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(provider.RequestTimeoutSeconds));
        try
        {
            using var response = await _httpClient.SendAsync(
                    httpRequest,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _ = await ReadResponseTextAsync(response, timeout.Token).ConfigureAwait(false);
                throw AgentProviderException.FromStatusCode(
                    (int)response.StatusCode,
                    httpRequest.RequestUri?.ToString(),
                    GetRetryAfter(response));
            }

            return await ReadAnthropicStreamAsync(
                    response,
                    provider,
                    onChunk,
                    timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw AgentProviderException.Timeout(httpRequest.RequestUri?.ToString(), exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw AgentProviderException.Protocol(
                "Provider returned invalid UTF-8 streaming data.",
                exception);
        }
        catch (HttpRequestException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw AgentProviderException.Network(exception, httpRequest.RequestUri?.ToString());
        }
    }

    private static HttpRequestMessage CreateAnthropicRequest(
        AgentProviderSettings provider,
        JsonObject body,
        string accept)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            AgentProviderConfiguration.BuildAnthropicMessagesUri(provider));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        var apiKey = AgentProviderConfiguration.GetApiKey(provider);
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        request.Content = new StringContent(
            SerializeRequest(body),
            Encoding.UTF8,
            "application/json");
        return request;
    }

    private static JsonObject BuildChatRequestBody(
        AgentProviderSettings provider,
        AgentModelRequest request,
        bool stream)
    {
        var body = new JsonObject
        {
            ["model"] = AgentProviderConfiguration.GetEffectiveModelId(provider, request.Model),
            ["messages"] = ToJsonArray(request.Messages.Select(ToWireMessage)),
            ["stream"] = stream
        };
        if (stream)
            body["stream_options"] = new JsonObject { ["include_usage"] = true };
        SetIfNotNull(body, "temperature", request.Temperature);
        SetIfNotNull(body, "max_tokens", request.MaxTokens);
        SetIfNotNull(body, "reasoning_effort", ToWireReasoningEffort(request.ReasoningEffort));
        SetIfNotNull(body, "tools", request.Tools == null ? null : ToJsonArray(request.Tools.Select(ToWireTool)));
        if (request.Tools is { Count: > 0 })
            body["tool_choice"] = "auto";
        return body;
    }

    private static JsonObject BuildResponsesRequestBody(
        AgentProviderSettings provider,
        AgentModelRequest request,
        bool stream)
    {
        var body = new JsonObject
        {
            ["model"] = AgentProviderConfiguration.GetEffectiveModelId(provider, request.Model),
            ["input"] = ToJsonArray(request.Messages.SelectMany(ToResponsesInput)),
            ["stream"] = stream,
            ["store"] = false
        };
        SetIfNotNull(body, "temperature", request.Temperature);
        SetIfNotNull(body, "max_output_tokens", request.MaxTokens);
        SetIfNotNull(body, "reasoning", BuildResponsesReasoning(request.ReasoningEffort));
        SetIfNotNull(body, "tools", request.Tools == null ? null : ToJsonArray(request.Tools.Select(ToResponsesTool)));
        if (request.Tools is { Count: > 0 })
            body["tool_choice"] = "auto";
        return body;
    }

    private static JsonObject BuildAnthropicRequestBody(
        AgentProviderSettings provider,
        AgentModelRequest request,
        bool stream)
    {
        var system = request.Messages
            .Where(message => string.Equals(message.Role, "system", StringComparison.OrdinalIgnoreCase))
            .Select(message => message.Content)
            .Where(content => !string.IsNullOrWhiteSpace(content))
            .ToArray();
        var body = new JsonObject
        {
            ["model"] = AgentProviderConfiguration.GetEffectiveModelId(provider, request.Model),
            ["max_tokens"] = request.MaxTokens is > 0 ? request.MaxTokens.Value : 4096
        };
        SetIfNotNull(body, "system", system.Length == 0 ? null : string.Join("\n\n", system));
        body["messages"] = ToJsonArray(request.Messages
            .Where(message => !string.Equals(message.Role, "system", StringComparison.OrdinalIgnoreCase))
            .Select(ToAnthropicMessage));
        body["stream"] = stream;
        SetIfNotNull(body, "temperature", request.Temperature);
        SetIfNotNull(body, "tools", request.Tools == null ? null : ToJsonArray(request.Tools.Select(ToAnthropicTool)));
        SetIfNotNull(body, "thinking", BuildAnthropicThinking(request.ReasoningEffort));
        if (request.Tools is { Count: > 0 })
            body["tool_choice"] = new JsonObject { ["type"] = "auto" };
        return body;
    }

    private static string? ToWireReasoningEffort(AgentReasoningEffort effort)
        => effort switch
        {
            AgentReasoningEffort.Low => "low",
            AgentReasoningEffort.Medium => "medium",
            AgentReasoningEffort.High => "high",
            _ => null
        };

    private static JsonObject? BuildResponsesReasoning(AgentReasoningEffort effort)
        => effort == AgentReasoningEffort.None
            ? null
            : new JsonObject { ["effort"] = ToWireReasoningEffort(effort) };

    private static JsonObject? BuildAnthropicThinking(AgentReasoningEffort effort)
        => effort == AgentReasoningEffort.None
            ? null
            : new JsonObject
            {
                ["type"] = "enabled",
                ["budget_tokens"] = effort switch
                {
                    AgentReasoningEffort.Low => 1024,
                    AgentReasoningEffort.Medium => 4096,
                    _ => 8192
                }
            };

    private static JsonObject ToAnthropicMessage(AgentChatMessage message)
    {
        var role = message.Role.Trim().ToLowerInvariant();
        if (role == "tool")
        {
            var toolResult = new JsonObject
            {
                ["type"] = "tool_result"
            };
            SetIfNotNull(toolResult, "tool_use_id", message.ToolCallId);
            SetIfNotNull(toolResult, "content", message.Content);
            return new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(toolResult)
            };
        }

        if (role == "assistant" && message.ToolCalls is { Count: > 0 })
        {
            var blocks = new JsonArray();
            if (!string.IsNullOrWhiteSpace(message.Content))
                blocks.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = message.Content });
            foreach (var call in message.ToolCalls)
            {
                var block = new JsonObject
                {
                    ["type"] = "tool_use"
                };
                SetIfNotNull(block, "id", call.Id);
                SetIfNotNull(block, "name", call.Name);
                block["input"] = ToJsonNode(ParseToolArguments(call.Arguments));
                blocks.Add((JsonNode)block);
            }

            return new JsonObject { ["role"] = "assistant", ["content"] = blocks };
        }

        if (message.ContentParts is { Count: > 0 })
        {
            var blocks = new JsonArray();
            if (!string.IsNullOrWhiteSpace(message.Content))
                blocks.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = message.Content });
            foreach (var part in message.ContentParts)
            {
                if (string.Equals(part.Type, "image", StringComparison.OrdinalIgnoreCase))
                {
                    var source = new JsonObject
                    {
                        ["type"] = "base64",
                        ["media_type"] = part.MediaType ?? "image/png"
                    };
                    SetIfNotNull(source, "data", part.Data);
                    blocks.Add((JsonNode)new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = source
                    });
                }
                else
                {
                    blocks.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = FormatTextPart(part) });
                }
            }

            return new JsonObject { ["role"] = role == "assistant" ? "assistant" : "user", ["content"] = blocks };
        }

        var plain = new JsonObject { ["role"] = role == "assistant" ? "assistant" : "user" };
        SetIfNotNull(plain, "content", message.Content);
        return plain;
    }

    private static JsonObject ToAnthropicTool(AgentToolDefinition tool)
    {
        var obj = new JsonObject { ["name"] = tool.Name };
        SetIfNotNull(obj, "description", tool.Description);
        obj["input_schema"] = ToJsonNode(tool.Parameters);
        return obj;
    }

    private static JsonElement ParseToolArguments(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }
    }

    private static async Task<AgentModelResponse> ReadAnthropicStreamAsync(
        HttpResponseMessage response,
        AgentProviderSettings provider,
        Action<AgentModelStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 16 * 1024);
        var text = new StringBuilder();
        var toolBuffers = new Dictionary<int, StreamingToolCallBuffer>();
        var rawResponse = new StringBuilder();
        var dataBuilder = new StringBuilder();
        var eventType = string.Empty;
        var sawSsePayload = false;
        var model = AgentProviderConfiguration.GetEffectiveModelId(provider);
        int? inputTokens = null;
        int? outputTokens = null;

        async Task ProcessDataAsync()
        {
            if (dataBuilder.Length == 0)
                return;
            ProcessAnthropicStreamData(
                eventType,
                dataBuilder.ToString(),
                toolBuffers,
                text,
                ref model,
                ref inputTokens,
                ref outputTokens,
                onChunk);
            dataBuilder.Clear();
            eventType = string.Empty;
            await Task.CompletedTask;
        }

        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            if (line.Length == 0)
            {
                await ProcessDataAsync().ConfigureAwait(false);
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventType = line[6..].Trim();
                sawSsePayload = true;
                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (dataBuilder.Length > 0)
                    dataBuilder.Append('\n');
                dataBuilder.Append(line[5..].TrimStart());
                sawSsePayload = true;
                continue;
            }

            if (!sawSsePayload)
            {
                if (rawResponse.Length > 0)
                    rawResponse.Append('\n');
                rawResponse.Append(line);
            }
        }

        await ProcessDataAsync().ConfigureAwait(false);
        if (!sawSsePayload && rawResponse.Length > 0)
        {
            var fallback = ParseAnthropicResponse(rawResponse.ToString(), provider);
            if (!string.IsNullOrEmpty(fallback.Text))
                onChunk(new AgentModelStreamChunk(fallback.Text));
            return fallback;
        }

        var toolCalls = toolBuffers.Values
            .OrderBy(buffer => buffer.Index)
            .Where(buffer => !string.IsNullOrWhiteSpace(buffer.Id) ||
                             !string.IsNullOrWhiteSpace(buffer.Name) ||
                             buffer.Arguments.Length > 0)
            .Select(buffer => CreateValidatedToolCall(
                buffer.Id,
                buffer.Name,
                buffer.Arguments.ToString()))
            .ToArray();
        return new AgentModelResponse(
            text.ToString(),
            model,
            provider.BuiltinId,
            inputTokens,
            outputTokens,
            toolCalls.Length == 0 ? null : toolCalls);
    }

    private static void ProcessAnthropicStreamData(
        string eventType,
        string data,
        Dictionary<int, StreamingToolCallBuffer> toolBuffers,
        StringBuilder text,
        ref string model,
        ref int? inputTokens,
        ref int? outputTokens,
        Action<AgentModelStreamChunk> onChunk)
    {
        if (data == "[DONE]")
            return;

        using var document = JsonDocument.Parse(data);
        var root = document.RootElement;
        var effectiveType = string.IsNullOrWhiteSpace(eventType)
            ? ReadString(root, "type")
            : eventType;
        if (effectiveType == "message_start" &&
            root.TryGetProperty("message", out var message) &&
            message.ValueKind == JsonValueKind.Object)
        {
            model = ReadString(message, "model") is { Length: > 0 } value ? value : model;
            if (message.TryGetProperty("usage", out var usage))
                inputTokens = ReadInt(usage, "input_tokens") ?? inputTokens;
            return;
        }

        if (effectiveType == "content_block_start" &&
            root.TryGetProperty("content_block", out var block) &&
            block.ValueKind == JsonValueKind.Object &&
            ReadString(block, "type").Equals("tool_use", StringComparison.OrdinalIgnoreCase))
        {
            var index = root.TryGetProperty("index", out var indexElement) &&
                        indexElement.TryGetInt32(out var parsedIndex)
                ? parsedIndex
                : toolBuffers.Count;
            if (toolBuffers.Count >= MaximumToolCalls && !toolBuffers.ContainsKey(index))
                throw AgentProviderException.Protocol(
                    $"Provider response contained more than {MaximumToolCalls} tool calls.");
            if (!toolBuffers.TryGetValue(index, out var buffer))
            {
                buffer = new StreamingToolCallBuffer(index);
                toolBuffers[index] = buffer;
            }
            buffer.Id = ReadString(block, "id");
            buffer.Name = ReadString(block, "name");
            if (block.TryGetProperty("input", out var input) &&
                (input.ValueKind != JsonValueKind.Object || input.EnumerateObject().Any()))
            {
                buffer.Arguments.Append(input.GetRawText());
            }
            return;
        }

        if (effectiveType == "content_block_delta" &&
            root.TryGetProperty("delta", out var delta) &&
            delta.ValueKind == JsonValueKind.Object)
        {
            var index = root.TryGetProperty("index", out var indexElement) &&
                        indexElement.TryGetInt32(out var parsedIndex)
                ? parsedIndex
                : 0;
            var deltaType = ReadString(delta, "type");
            if (deltaType.Equals("text_delta", StringComparison.OrdinalIgnoreCase))
            {
                var value = ReadString(delta, "text");
                if (!string.IsNullOrEmpty(value))
                {
                    text.Append(value);
                    EnsureStreamingResponseSize(text.Length);
                    onChunk(new AgentModelStreamChunk(value));
                }
            }
            else if (deltaType.Equals("input_json_delta", StringComparison.OrdinalIgnoreCase))
            {
                if (!toolBuffers.TryGetValue(index, out var buffer))
                {
                    if (toolBuffers.Count >= MaximumToolCalls)
                        throw AgentProviderException.Protocol(
                            $"Provider response contained more than {MaximumToolCalls} tool calls.");
                    buffer = new StreamingToolCallBuffer(index);
                    toolBuffers[index] = buffer;
                }
                buffer.Arguments.Append(ReadString(delta, "partial_json"));
            }
            return;
        }

        if (effectiveType == "message_delta" &&
            root.TryGetProperty("usage", out var messageUsage))
        {
            outputTokens = ReadInt(messageUsage, "output_tokens") ?? outputTokens;
        }
    }

    private static bool ProcessChatStreamData(
        string data,
        Dictionary<int, StreamingToolCallBuffer> toolBuffers,
        StringBuilder text,
        ref string model,
        ref int? inputTokens,
        ref int? outputTokens,
        Action<AgentModelStreamChunk> onChunk)
    {
        if (data == "[DONE]")
            return true;

        using var document = JsonDocument.Parse(data);
        var root = document.RootElement;
        var modelText = ReadString(root, "model");
        if (!string.IsNullOrWhiteSpace(modelText))
            model = modelText;
        if (root.TryGetProperty("usage", out var usage))
        {
            inputTokens = ReadInt(usage, "prompt_tokens") ?? inputTokens;
            outputTokens = ReadInt(usage, "completion_tokens") ?? outputTokens;
        }

        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return false;
        }

        var choice = choices[0];
        if (choice.TryGetProperty("delta", out var delta) &&
            delta.ValueKind == JsonValueKind.Object)
        {
            var thinking = ReadString(delta, "reasoning_content");
            if (string.IsNullOrEmpty(thinking))
                thinking = ReadString(delta, "reasoning");
            if (!string.IsNullOrEmpty(thinking))
                onChunk(new AgentModelStreamChunk(Thinking: thinking));

            var content = delta.TryGetProperty("content", out var contentElement)
                ? ReadContentText(contentElement)
                : string.Empty;
            if (!string.IsNullOrEmpty(content))
            {
                text.Append(content);
                EnsureStreamingResponseSize(text.Length);
                onChunk(new AgentModelStreamChunk(content));
            }

            if (delta.TryGetProperty("tool_calls", out var toolCalls) &&
                toolCalls.ValueKind == JsonValueKind.Array)
            {
                foreach (var fragment in toolCalls.EnumerateArray())
                {
                    var index = fragment.TryGetProperty("index", out var indexElement) &&
                                indexElement.TryGetInt32(out var parsedIndex)
                        ? parsedIndex
                        : toolBuffers.Count;
                    if (!toolBuffers.TryGetValue(index, out var buffer))
                    {
                        if (toolBuffers.Count >= MaximumToolCalls)
                            throw AgentProviderException.Protocol(
                                $"Provider response contained more than {MaximumToolCalls} tool calls.");
                        buffer = new StreamingToolCallBuffer(index);
                        toolBuffers[index] = buffer;
                    }

                    var id = ReadString(fragment, "id");
                    if (!string.IsNullOrWhiteSpace(id) && string.IsNullOrEmpty(buffer.Id))
                        buffer.Id = id;
                    if (fragment.TryGetProperty("function", out var function) &&
                        function.ValueKind == JsonValueKind.Object)
                    {
                        var name = ReadString(function, "name");
                        if (!string.IsNullOrWhiteSpace(name))
                            buffer.Name = name;
                        buffer.Arguments.Append(ReadString(function, "arguments"));
                    }
                }
            }
        }

        return false;
    }

    private static async Task<AgentModelResponse> ReadResponsesStreamAsync(
        HttpResponseMessage response,
        AgentProviderSettings provider,
        Action<AgentModelStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 16 * 1024);
        var text = new StringBuilder();
        var toolBuffers = new Dictionary<string, StreamingToolCallBuffer>(StringComparer.Ordinal);
        var rawResponse = new StringBuilder();
        var dataBuilder = new StringBuilder();
        var sawSsePayload = false;
        var model = AgentProviderConfiguration.GetEffectiveModelId(provider);
        int? inputTokens = null;
        int? outputTokens = null;
        IReadOnlyList<AgentToolCall>? completedToolCalls = null;
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            if (line.Length == 0)
            {
                if (dataBuilder.Length > 0)
                {
                    ProcessResponsesStreamData(
                        dataBuilder.ToString(),
                        toolBuffers,
                        text,
                        ref model,
                        ref inputTokens,
                        ref outputTokens,
                        ref completedToolCalls,
                        onChunk,
                        provider);
                    dataBuilder.Clear();
                }

                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (dataBuilder.Length > 0)
                    dataBuilder.Append('\n');
                dataBuilder.Append(line[5..].TrimStart());
                sawSsePayload = true;
                continue;
            }

            if (!sawSsePayload && !line.StartsWith("event:", StringComparison.Ordinal))
            {
                if (rawResponse.Length > 0)
                    rawResponse.Append('\n');
                rawResponse.Append(line);
            }
        }

        if (dataBuilder.Length > 0)
        {
            ProcessResponsesStreamData(
                dataBuilder.ToString(),
                toolBuffers,
                text,
                ref model,
                ref inputTokens,
                ref outputTokens,
                ref completedToolCalls,
                onChunk,
                provider);
        }

        if (!sawSsePayload && rawResponse.Length > 0)
        {
            var responseText = ParseResponsesResponse(rawResponse.ToString(), provider);
            if (!string.IsNullOrEmpty(responseText.Text))
                onChunk(new AgentModelStreamChunk(responseText.Text));
            return responseText;
        }

        if (completedToolCalls is { Count: > 0 })
        {
            return new AgentModelResponse(
                text.ToString(),
                model,
                provider.BuiltinId,
                inputTokens,
                outputTokens,
                completedToolCalls);
        }

        var toolCalls = toolBuffers.Values
            .OrderBy(buffer => buffer.Index)
            .Where(buffer => !string.IsNullOrWhiteSpace(buffer.Id) ||
                             !string.IsNullOrWhiteSpace(buffer.Name) ||
                             buffer.Arguments.Length > 0)
            .Select(buffer => CreateValidatedToolCall(
                buffer.Id,
                buffer.Name,
                buffer.Arguments.ToString()))
            .ToArray();
        return new AgentModelResponse(
            text.ToString(),
            model,
            provider.BuiltinId,
            inputTokens,
            outputTokens,
            toolCalls.Length == 0 ? null : toolCalls);
    }

    private static void ProcessResponsesStreamData(
        string data,
        Dictionary<string, StreamingToolCallBuffer> toolBuffers,
        StringBuilder text,
        ref string model,
        ref int? inputTokens,
        ref int? outputTokens,
        ref IReadOnlyList<AgentToolCall>? completedToolCalls,
        Action<AgentModelStreamChunk> onChunk,
        AgentProviderSettings provider)
    {
        if (data == "[DONE]")
            return;

        using var document = JsonDocument.Parse(data);
        var root = document.RootElement;
        var eventType = ReadString(root, "type");
        if (eventType == "response.output_text.delta")
        {
            var delta = ReadString(root, "delta");
            if (!string.IsNullOrEmpty(delta))
            {
                text.Append(delta);
                EnsureStreamingResponseSize(text.Length);
                onChunk(new AgentModelStreamChunk(delta));
            }
            return;
        }

        if (eventType is "response.reasoning_summary_text.delta" or "response.reasoning_text.delta")
        {
            var thinking = ReadString(root, "delta");
            if (!string.IsNullOrEmpty(thinking))
                onChunk(new AgentModelStreamChunk(Thinking: thinking));
            return;
        }

        if (eventType == "response.function_call_arguments.delta")
        {
            var key = ReadString(root, "item_id");
            if (string.IsNullOrWhiteSpace(key))
                key = ReadString(root, "call_id");
            if (string.IsNullOrWhiteSpace(key))
                key = $"responses_call_{toolBuffers.Count}";
            if (!toolBuffers.TryGetValue(key, out var buffer))
            {
                if (toolBuffers.Count >= MaximumToolCalls)
                    throw AgentProviderException.Protocol(
                        $"Provider response contained more than {MaximumToolCalls} tool calls.");
                buffer = new StreamingToolCallBuffer(toolBuffers.Count) { Id = key };
                toolBuffers[key] = buffer;
            }
            buffer.Arguments.Append(ReadString(root, "delta"));
            return;
        }

        if (eventType is "response.output_item.added" or "response.output_item.done")
        {
            if (!root.TryGetProperty("item", out var item) ||
                item.ValueKind != JsonValueKind.Object ||
                !ReadString(item, "type").Equals("function_call", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var key = ReadString(item, "id");
            if (string.IsNullOrWhiteSpace(key))
                key = ReadString(item, "call_id");
            if (string.IsNullOrWhiteSpace(key))
                key = $"responses_call_{toolBuffers.Count}";
            if (!toolBuffers.TryGetValue(key, out var buffer))
            {
                if (toolBuffers.Count >= MaximumToolCalls)
                throw AgentProviderException.Protocol(
                    $"Provider response contained more than {MaximumToolCalls} tool calls.");
                buffer = new StreamingToolCallBuffer(toolBuffers.Count);
                toolBuffers[key] = buffer;
            }

            buffer.Id ??= ReadString(item, "call_id");
            buffer.Id ??= ReadString(item, "id");
            buffer.Name = ReadString(item, "name");
            var arguments = ReadString(item, "arguments");
            if (!string.IsNullOrEmpty(arguments) && buffer.Arguments.Length == 0)
                buffer.Arguments.Append(arguments);
            return;
        }

        if (eventType == "response.completed" &&
            root.TryGetProperty("response", out var completed) &&
            completed.ValueKind == JsonValueKind.Object)
        {
            var finalResponse = ParseResponsesResponse(completed.GetRawText(), provider);
            model = finalResponse.Model;
            inputTokens = finalResponse.InputTokens ?? inputTokens;
            outputTokens = finalResponse.OutputTokens ?? outputTokens;
            completedToolCalls = finalResponse.ToolCalls;
            if (text.Length == 0 && !string.IsNullOrEmpty(finalResponse.Text))
            {
                text.Append(finalResponse.Text);
                onChunk(new AgentModelStreamChunk(finalResponse.Text));
            }
        }
    }

    private static string ReadContentText(JsonElement content)
        => content.ValueKind == JsonValueKind.String
            ? content.GetString() ?? string.Empty
            : ExtractTextParts(content);

    private static void EnsureStreamingResponseSize(int characterCount)
    {
        if (characterCount > MaximumResponseCharacters)
            throw AgentProviderException.Protocol("Provider response is too large.");
    }

    private sealed class StreamingToolCallBuffer
    {
        public StreamingToolCallBuffer(int index)
        {
            Index = index;
        }

        public int Index { get; }
        public string? Id { get; set; }
        public string? Name { get; set; }
        public StringBuilder Arguments { get; } = new();
    }

    private async Task<AgentModelResponse> CompleteResponsesAsync(
        AgentProviderSettings provider,
        AgentModelRequest request,
        CancellationToken cancellationToken)
    {
        var body = BuildResponsesRequestBody(provider, request, stream: false);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            AgentProviderConfiguration.BuildResponsesUri(provider));
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var apiKey = AgentProviderConfiguration.GetApiKey(provider);
        if (!string.IsNullOrEmpty(apiKey))
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        httpRequest.Content = new StringContent(
            SerializeRequest(body),
            Encoding.UTF8,
            "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(provider.RequestTimeoutSeconds));
        try
        {
            using var response = await _httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            var responseText = await ReadResponseTextAsync(response, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw AgentProviderException.FromStatusCode(
                    (int)response.StatusCode,
                    httpRequest.RequestUri?.ToString(),
                    GetRetryAfter(response));
            }

            try
            {
                return ParseResponsesResponse(responseText, provider);
            }
            catch (AgentProviderException)
            {
                throw;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                throw AgentProviderException.Protocol(
                    "Provider returned an invalid Responses API response.",
                    exception);
            }
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw AgentProviderException.Timeout(httpRequest.RequestUri?.ToString(), exception);
        }
        catch (HttpRequestException exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (exception.StatusCode is { } statusCode)
                throw AgentProviderException.FromStatusCode(
                    (int)statusCode,
                    httpRequest.RequestUri?.ToString());
            throw AgentProviderException.Network(exception, httpRequest.RequestUri?.ToString());
        }
    }

    private static AgentModelResponse ParseChatResponse(
        string responseText,
        AgentProviderSettings provider)
    {
        try
        {
            return ParseResponse(responseText, provider);
        }
        catch (AgentProviderException)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw AgentProviderException.Protocol(
                "Provider returned an invalid Chat Completions response.",
                exception);
        }
    }

    private static AgentModelResponse ParseAnthropicResponse(
        string responseText,
        AgentProviderSettings provider)
    {
        try
        {
            if (responseText.Length > MaximumResponseCharacters)
                throw AgentProviderException.Protocol("Provider response is too large.");

            using var document = JsonDocument.Parse(responseText);
            var root = document.RootElement;
            if (!root.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.Array)
            {
                throw AgentProviderException.Protocol(
                    "Provider response did not contain Anthropic content blocks.");
            }

            var text = new StringBuilder();
            var toolCalls = new List<AgentToolCall>();
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object)
                    continue;

                var type = ReadString(block, "type");
                if (type.Equals("text", StringComparison.OrdinalIgnoreCase))
                {
                    text.Append(ReadString(block, "text"));
                    EnsureStreamingResponseSize(text.Length);
                    continue;
                }

                if (type.Equals("tool_use", StringComparison.OrdinalIgnoreCase))
                {
                    if (toolCalls.Count >= MaximumToolCalls)
                        throw AgentProviderException.Protocol(
                            $"Provider response contained more than {MaximumToolCalls} tool calls.");

                    var input = block.TryGetProperty("input", out var inputElement)
                        ? inputElement.GetRawText()
                        : "{}";
                    toolCalls.Add(CreateValidatedToolCall(
                        ReadString(block, "id"),
                        ReadString(block, "name"),
                        input));
                }
            }

            var model = ReadString(root, "model");
            if (string.IsNullOrWhiteSpace(model))
                model = AgentProviderConfiguration.GetEffectiveModelId(provider);
            var usage = root.TryGetProperty("usage", out var usageElement)
                ? usageElement
                : default;
            return new AgentModelResponse(
                text.ToString(),
                model,
                provider.BuiltinId,
                ReadInt(usage, "input_tokens"),
                ReadInt(usage, "output_tokens"),
                toolCalls.Count == 0 ? null : toolCalls);
        }
        catch (AgentProviderException)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw AgentProviderException.Protocol(
                "Provider returned an invalid Anthropic Messages response.",
                exception);
        }
    }

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
            return delta;

        if (retryAfter?.Date is { } date)
        {
            var remaining = date - DateTimeOffset.UtcNow;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return null;
    }

    private static AgentModelResponse ParseResponse(string responseText, AgentProviderSettings provider)
    {
        if (responseText.Length > MaximumResponseCharacters)
            throw AgentProviderException.Protocol("Provider response is too large.");

        using var document = JsonDocument.Parse(responseText);
        var root = document.RootElement;
        var choices = root.TryGetProperty("choices", out var choicesElement) &&
                      choicesElement.ValueKind == JsonValueKind.Array
            ? choicesElement
            : throw AgentProviderException.Protocol("Provider response did not contain choices.");
        if (choices.GetArrayLength() == 0)
            throw AgentProviderException.Protocol("Provider response contained no choices.");

        var first = choices[0];
        if (!first.TryGetProperty("message", out var message) ||
            message.ValueKind != JsonValueKind.Object)
        {
            throw AgentProviderException.Protocol("Provider response did not contain a message.");
        }

        var content = message.TryGetProperty("content", out var contentElement)
            ? contentElement
            : default;
        var text = content.ValueKind == JsonValueKind.String
            ? content.GetString() ?? string.Empty
            : ExtractTextParts(content);
        var toolCalls = ParseToolCalls(message);
        var model = root.TryGetProperty("model", out var modelElement) &&
                    modelElement.ValueKind == JsonValueKind.String
            ? modelElement.GetString() ?? AgentProviderConfiguration.GetEffectiveModelId(provider)
            : AgentProviderConfiguration.GetEffectiveModelId(provider);
        var usage = root.TryGetProperty("usage", out var usageElement) ? usageElement : default;
        var inputTokens = ReadInt(usage, "prompt_tokens");
        var outputTokens = ReadInt(usage, "completion_tokens");

        return new AgentModelResponse(text, model, provider.BuiltinId, inputTokens, outputTokens, toolCalls);
    }

    private static JsonObject ToWireMessage(AgentChatMessage message)
    {
        var role = message.Role.Trim().ToLowerInvariant();
        if (role == "assistant" && message.ToolCalls is { Count: > 0 })
        {
            var obj = new JsonObject { ["role"] = role };
            if (!string.IsNullOrEmpty(message.Content))
                obj["content"] = message.Content;
            obj["tool_calls"] = ToJsonArray(message.ToolCalls.Select(call =>
            {
                var callObj = new JsonObject();
                SetIfNotNull(callObj, "id", call.Id);
                callObj["type"] = "function";
                var fnObj = new JsonObject();
                SetIfNotNull(fnObj, "name", call.Name);
                SetIfNotNull(fnObj, "arguments", call.Arguments);
                callObj["function"] = fnObj;
                return callObj;
            }));
            return obj;
        }

        if (role == "assistant" && !string.IsNullOrWhiteSpace(message.ToolName))
        {
            var callObj = new JsonObject();
            SetIfNotNull(callObj, "id", message.ToolCallId);
            callObj["type"] = "function";
            callObj["function"] = new JsonObject
            {
                ["name"] = message.ToolName,
                ["arguments"] = message.ToolArguments ?? "{}"
            };
            return new JsonObject
            {
                ["role"] = role,
                ["tool_calls"] = new JsonArray(callObj)
            };
        }

        if (role == "tool")
        {
            var toolMsg = new JsonObject { ["role"] = role };
            SetIfNotNull(toolMsg, "tool_call_id", message.ToolCallId);
            SetIfNotNull(toolMsg, "content", message.Content);
            return toolMsg;
        }

        if (message.ContentParts is { Count: > 0 })
        {
            return new JsonObject
            {
                ["role"] = role,
                ["content"] = ToJsonArray(ToChatContentParts(message))
            };
        }

        var plain = new JsonObject { ["role"] = role };
        SetIfNotNull(plain, "content", message.Content);
        return plain;
    }

    private static IEnumerable<JsonNode> ToChatContentParts(AgentChatMessage message)
    {
        if (!string.IsNullOrEmpty(message.Content))
            yield return new JsonObject { ["type"] = "text", ["text"] = message.Content };

        foreach (var part in message.ContentParts ?? [])
        {
            if (string.Equals(part.Type, "image", StringComparison.OrdinalIgnoreCase))
            {
                yield return new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = BuildImageDataUrl(part) }
                };
            }
            else
            {
                yield return new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = FormatTextPart(part)
                };
            }
        }
    }

    private static JsonObject ToWireTool(AgentToolDefinition tool)
    {
        var fn = new JsonObject { ["name"] = tool.Name };
        SetIfNotNull(fn, "description", tool.Description);
        fn["parameters"] = ToJsonNode(tool.Parameters);
        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = fn
        };
    }

    private static IEnumerable<JsonNode> ToResponsesInput(AgentChatMessage message)
    {
        var role = message.Role.Trim().ToLowerInvariant();
        if (role == "tool")
        {
            if (!string.IsNullOrWhiteSpace(message.ToolCallId))
            {
                var item = new JsonObject
                {
                    ["type"] = "function_call_output",
                    ["call_id"] = message.ToolCallId
                };
                SetIfNotNull(item, "output", message.Content);
                yield return item;
            }

            yield break;
        }

        if (role == "assistant" && message.ToolCalls is { Count: > 0 })
        {
            if (!string.IsNullOrWhiteSpace(message.Content))
                yield return new JsonObject { ["role"] = role, ["content"] = message.Content };

            foreach (var toolCall in message.ToolCalls)
            {
                var callObj = new JsonObject { ["type"] = "function_call" };
                SetIfNotNull(callObj, "call_id", toolCall.Id);
                SetIfNotNull(callObj, "name", toolCall.Name);
                SetIfNotNull(callObj, "arguments", toolCall.Arguments);
                yield return callObj;
            }

            yield break;
        }

        if (role == "assistant" && !string.IsNullOrWhiteSpace(message.ToolName))
        {
            var callObj = new JsonObject { ["type"] = "function_call" };
            SetIfNotNull(callObj, "call_id", message.ToolCallId);
            callObj["name"] = message.ToolName;
            callObj["arguments"] = message.ToolArguments ?? "{}";
            yield return callObj;
            yield break;
        }

        if (message.ContentParts is { Count: > 0 })
        {
            yield return new JsonObject
            {
                ["role"] = role is "system" or "user" or "assistant" ? role : "user",
                ["content"] = ToJsonArray(ToResponsesContentParts(message))
            };
            yield break;
        }

        var msg = new JsonObject
        {
            ["role"] = role is "system" or "user" or "assistant" ? role : "user"
        };
        SetIfNotNull(msg, "content", message.Content);
        yield return msg;
    }

    private static IEnumerable<JsonNode> ToResponsesContentParts(AgentChatMessage message)
    {
        if (!string.IsNullOrEmpty(message.Content))
            yield return new JsonObject { ["type"] = "input_text", ["text"] = message.Content };

        foreach (var part in message.ContentParts ?? [])
        {
            if (string.Equals(part.Type, "image", StringComparison.OrdinalIgnoreCase))
            {
                yield return new JsonObject
                {
                    ["type"] = "input_image",
                    ["image_url"] = BuildImageDataUrl(part),
                    ["detail"] = "auto"
                };
            }
            else
            {
                yield return new JsonObject
                {
                    ["type"] = "input_text",
                    ["text"] = FormatTextPart(part)
                };
            }
        }
    }

    private static string BuildImageDataUrl(AgentContentPart part)
    {
        var mediaType = string.IsNullOrWhiteSpace(part.MediaType)
            ? "image/png"
            : part.MediaType.Trim();
        return $"data:{mediaType};base64,{part.Data}";
    }

    private static string FormatTextPart(AgentContentPart part)
    {
        var filePrefix = string.IsNullOrWhiteSpace(part.FileName)
            ? string.Empty
            : $"[Attached document: {part.FileName}]\n";
        return filePrefix + (part.Text ?? string.Empty);
    }

    private static JsonObject ToResponsesTool(AgentToolDefinition tool)
    {
        var obj = new JsonObject
        {
            ["type"] = "function",
            ["name"] = tool.Name
        };
        SetIfNotNull(obj, "description", tool.Description);
        obj["parameters"] = ToJsonNode(tool.Parameters);
        return obj;
    }

    private static AgentModelResponse ParseResponsesResponse(
        string responseText,
        AgentProviderSettings provider)
    {
        if (responseText.Length > MaximumResponseCharacters)
            throw AgentProviderException.Protocol("Provider response is too large.");

        using var document = JsonDocument.Parse(responseText);
        var root = document.RootElement;
        var text = root.TryGetProperty("output_text", out var outputText) &&
                   outputText.ValueKind == JsonValueKind.String
            ? outputText.GetString() ?? string.Empty
            : string.Empty;
        var toolCalls = new List<AgentToolCall>();

        if (root.TryGetProperty("output", out var output) &&
            output.ValueKind == JsonValueKind.Array)
        {
            var functionCallIndex = 0;
            foreach (var item in output.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                var type = ReadString(item, "type");
                if (type.Equals("message", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrEmpty(text))
                {
                    text = ExtractResponsesText(item);
                    continue;
                }

                if (!type.Equals("function_call", StringComparison.OrdinalIgnoreCase))
                    continue;

                var callId = ReadString(item, "call_id");
                if (string.IsNullOrWhiteSpace(callId))
                    callId = ReadString(item, "id");
                if (string.IsNullOrWhiteSpace(callId))
                    callId = $"responses_call_{functionCallIndex}";

                var name = ReadString(item, "name");
                var arguments = ReadString(item, "arguments");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    if (toolCalls.Count >= MaximumToolCalls)
                    {
                        throw AgentProviderException.Protocol(
                            $"Provider response contained more than {MaximumToolCalls} tool calls.");
                    }

                    toolCalls.Add(CreateValidatedToolCall(callId, name, arguments));
                    functionCallIndex++;
                }
            }
        }

        var model = ReadString(root, "model");
        if (string.IsNullOrWhiteSpace(model))
            model = AgentProviderConfiguration.GetEffectiveModelId(provider);
        var usage = root.TryGetProperty("usage", out var usageElement) ? usageElement : default;

        return new AgentModelResponse(
            text,
            model,
            provider.BuiltinId,
            ReadInt(usage, "input_tokens"),
            ReadInt(usage, "output_tokens"),
            toolCalls.Count == 0 ? null : toolCalls);
    }

    private static string ExtractResponsesText(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var item in content.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            if (!ReadString(item, "type").Equals("output_text", StringComparison.OrdinalIgnoreCase))
                continue;
            builder.Append(ReadString(item, "text"));
        }

        return builder.ToString();
    }

    private static string ReadString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static IReadOnlyList<AgentToolCall>? ParseToolCalls(JsonElement message)
    {
        if (!message.TryGetProperty("tool_calls", out var calls) ||
            calls.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        if (calls.GetArrayLength() > MaximumToolCalls)
            throw AgentProviderException.Protocol(
                $"Provider response contained more than {MaximumToolCalls} tool calls.");

        var parsed = new List<AgentToolCall>();
        foreach (var call in calls.EnumerateArray())
        {
            if (call.ValueKind != JsonValueKind.Object ||
                !call.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String ||
                !call.TryGetProperty("function", out var function) ||
                function.ValueKind != JsonValueKind.Object ||
                !function.TryGetProperty("name", out var name) ||
                name.ValueKind != JsonValueKind.String)
            {
            throw AgentProviderException.Protocol("Provider response contained an invalid tool call.");
            }

            var arguments = function.TryGetProperty("arguments", out var argumentElement) &&
                            argumentElement.ValueKind == JsonValueKind.String
                ? argumentElement.GetString() ?? "{}"
                : "{}";
            parsed.Add(CreateValidatedToolCall(
                id.GetString(),
                name.GetString(),
                arguments));
        }

        return parsed.Count == 0 ? null : parsed;
    }

    private static AgentToolCall CreateValidatedToolCall(
        string? id,
        string? name,
        string? arguments)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw AgentProviderException.Protocol("Provider response contained a tool call without an ID.");
        if (id.Length > AgentRunCoordinator.MaximumToolCallIdCharacters)
        {
            throw AgentProviderException.Protocol(
                $"Provider tool call ID cannot exceed {AgentRunCoordinator.MaximumToolCallIdCharacters} characters.");
        }

        if (string.IsNullOrWhiteSpace(name))
            throw AgentProviderException.Protocol("Provider response contained a tool call without a name.");
        if (name.Length > AgentRunCoordinator.MaximumToolNameCharacters)
        {
            throw AgentProviderException.Protocol(
                $"Provider tool name cannot exceed {AgentRunCoordinator.MaximumToolNameCharacters} characters.");
        }

        var normalizedArguments = arguments ?? "{}";
        if (normalizedArguments.Length > AgentRunCoordinator.MaximumToolArgumentsCharacters)
        {
            throw AgentProviderException.Protocol(
                $"Provider tool arguments cannot exceed {AgentRunCoordinator.MaximumToolArgumentsCharacters} characters.");
        }

        return new AgentToolCall(id, name, normalizedArguments);
    }

    private static string SerializeRequest(JsonObject body)
    {
        var json = body.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > MaximumRequestBytes)
        {
            throw AgentProviderException.Request(
                $"Provider request cannot exceed {MaximumRequestBytes} bytes.");
        }

        return json;
    }

    private static void SetIfNotNull(JsonObject target, string name, JsonNode? value)
    {
        if (value != null)
            target[name] = value;
    }

    private static void SetIfNotNull(JsonObject target, string name, string? value)
    {
        if (value != null)
            target[name] = value;
    }

    private static void SetIfNotNull(JsonObject target, string name, int? value)
    {
        if (value.HasValue)
            target[name] = value.Value;
    }

    private static void SetIfNotNull(JsonObject target, string name, double? value)
    {
        if (value.HasValue)
            target[name] = value.Value;
    }

    private static JsonArray ToJsonArray(IEnumerable<JsonNode> items)
    {
        var array = new JsonArray();
        foreach (var item in items)
            array.Add(item);
        return array;
    }

    private static JsonNode ToJsonNode(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return new JsonObject();

        return JsonSerializer.SerializeToNode(element, AppCamelCaseJsonContext.Default.JsonElement)
            ?? new JsonObject();
    }

    private static async Task<string> ReadResponseTextAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength > (long)MaximumResponseCharacters * 4)
            throw AgentProviderException.Protocol("Provider response is too large.");

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 16 * 1024);
        var builder = new StringBuilder(Math.Min(MaximumResponseCharacters, 16 * 1024));
        var buffer = new char[16 * 1024];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                break;

            if (builder.Length > MaximumResponseCharacters - read)
                throw AgentProviderException.Protocol("Provider response is too large.");
            builder.Append(buffer, 0, read);
        }

        return builder.ToString();
    }

    private static string ExtractTextParts(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Array)
            return string.Empty;

        var builder = new StringBuilder();
        foreach (var item in content.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                builder.Append(item.GetString());
                continue;
            }
            if (item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("text", out var text) &&
                text.ValueKind == JsonValueKind.String)
            {
                builder.Append(text.GetString());
            }
        }

        return builder.ToString();
    }

    private static int? ReadInt(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object &&
           element.TryGetProperty(name, out var value) &&
           value.TryGetInt32(out var result)
            ? result
            : null;

    private static void ValidateRequest(
        AgentProviderSettings provider,
        AgentModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(request);

        var validation = AgentProviderConfiguration.Validate(provider);
        if (!validation.IsValid)
            throw AgentProviderException.Request(validation.Message);

        if (request.Messages == null || request.Messages.Count == 0)
            throw AgentProviderException.Request("At least one chat message is required.");
        if (request.Messages.Count > MaximumMessages)
            throw AgentProviderException.Request($"At most {MaximumMessages} chat messages are supported.");
        if (request.Messages.Any(message =>
                message is null ||
                string.IsNullOrWhiteSpace(message.Role) ||
                message.Content is null ||
                message.Content.Length > MaximumMessageCharacters ||
                (!message.ContentParts?.Any() == true && string.IsNullOrWhiteSpace(message.Content)) ||
                !AreContentPartsValid(message.ContentParts) ||
                (message.Role.Equals("tool", StringComparison.OrdinalIgnoreCase) &&
                 string.IsNullOrWhiteSpace(message.ToolCallId))))
        {
            throw AgentProviderException.Request("Chat messages contain an invalid role or are too large.");
        }

        var capabilities = AgentProviderConfiguration.GetCapabilities(provider);
        if (request.Tools is { Count: > 0 } && !capabilities.SupportsTools)
        {
            throw AgentProviderException.Protocol(
                "The configured provider does not support Agent tool calls.");
        }

        if (request.Messages.Any(message =>
                message.ContentParts?.Any(part =>
                    string.Equals(part.Type, "image", StringComparison.OrdinalIgnoreCase)) == true) &&
            !capabilities.SupportsVision)
        {
            throw AgentProviderException.Protocol(
                "The configured provider does not support image input.");
        }
    }

    private static bool AreContentPartsValid(IReadOnlyList<AgentContentPart>? parts)
    {
        if (parts == null)
            return true;

        foreach (var part in parts)
        {
            if (part == null ||
                string.IsNullOrWhiteSpace(part.Type) ||
                (string.Equals(part.Type, "image", StringComparison.OrdinalIgnoreCase)
                    ? string.IsNullOrWhiteSpace(part.Data) ||
                      string.IsNullOrWhiteSpace(part.MediaType)
                    : string.IsNullOrWhiteSpace(part.Text)) ||
                part.Text?.Length > MaximumMessageCharacters)
            {
                return false;
            }
        }

        return true;
    }

    private static string TrimForError(string? text)
    {
        var normalized = text?.Replace('\r', ' ').Replace('\n', ' ').Trim() ?? string.Empty;
        return normalized.Length <= 500 ? normalized : normalized[..500] + "...";
    }

}
