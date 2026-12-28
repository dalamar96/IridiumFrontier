using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IridiumFrontier.AI;

public sealed record ChatMessage(string Role, string Content);

public sealed record ChatReply(string Content, int? PromptTokens, int? CompletionTokens, bool Truncated);

/// <summary>A failed model request, with a short machine-readable status.</summary>
public sealed class InferenceException(string status, string message) : Exception(message)
{
    public string Status => status;
}

/// <summary>Client for an OpenAI-compatible chat endpoint such as LM Studio.</summary>
public sealed class LmStudioClient(IHttpClientFactory factory, LocalInferenceOptions options)
{
    public const string HttpClientName = "local-inference";

    private readonly SemaphoreSlim slots = new(Math.Max(1, options.MaxConcurrentRequests));
    private bool structuredRefused;

    public LocalInferenceOptions Options => options;

    public async Task<ChatReply> ChatAsync(
        string model, IReadOnlyList<ChatMessage> messages, JsonObject schema, CancellationToken cancellationToken)
    {
        await slots.WaitAsync(cancellationToken);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            try
            {
                return await SendAsync(model, messages, schema, limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InferenceException("timeout", $"No reply within {options.TimeoutSeconds} seconds.");
            }
            catch (HttpRequestException ex)
            {
                throw new InferenceException("unavailable", ex.Message);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                throw new InferenceException("bad_response", "The endpoint returned an unexpected response.");
            }
        }
        finally
        {
            slots.Release();
        }
    }

    /// <summary>Model ids the endpoint reports, for diagnostics.</summary>
    public async Task<IReadOnlyList<string>> ModelsAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await Client().GetAsync("models", limit.Token);
            response.EnsureSuccessStatusCode();
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
            return [.. body.RootElement.GetProperty("data").EnumerateArray().Select(m => m.GetProperty("id").GetString() ?? "")];
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InferenceException("timeout", "The endpoint did not answer within 5 seconds.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InferenceException("unavailable", ex.Message);
        }
    }

    private HttpClient Client()
    {
        var client = factory.CreateClient(HttpClientName);
        client.BaseAddress = options.Endpoint();
        client.Timeout = Timeout.InfiniteTimeSpan; // Each request carries its own limit.
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        }

        return client;
    }

    private async Task<ChatReply> SendAsync(
        string model, IReadOnlyList<ChatMessage> messages, JsonObject schema, CancellationToken token)
    {
        var client = Client();
        while (true)
        {
            var structured = !structuredRefused;
            var request = new JsonObject
            {
                ["model"] = model,
                ["temperature"] = options.Temperature,
                ["max_tokens"] = options.MaxTokens,
                ["stream"] = false,
                ["messages"] = new JsonArray([.. messages.Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Content })]),
            };
            if (structured)
            {
                request["response_format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject { ["name"] = "decision", ["strict"] = true, ["schema"] = schema.DeepClone() },
                };
            }

            using var response = await client.PostAsJsonAsync("chat/completions", request, token);

            // Not every server or model accepts a schema; ask in plain text and validate as usual.
            if (structured && response.StatusCode == HttpStatusCode.BadRequest)
            {
                structuredRefused = true;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new InferenceException("http_error", $"HTTP {(int)response.StatusCode} from the model endpoint.");
            }

            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var choice = body.RootElement.GetProperty("choices")[0];
            var content = choice.GetProperty("message").GetProperty("content").GetString() ?? "";
            var truncated = choice.TryGetProperty("finish_reason", out var finish) && finish.GetString() == "length";
            int? prompt = null, completion = null;
            if (body.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                prompt = usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pv) ? pv : null;
                completion = usage.TryGetProperty("completion_tokens", out var c) && c.TryGetInt32(out var cv) ? cv : null;
            }

            return new ChatReply(content, prompt, completion, truncated);
        }
    }
}
