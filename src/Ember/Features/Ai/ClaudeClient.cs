using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ember.Features.Ai;

public sealed record ClaudeModel(string Id, string Name, bool SupportsFallback, string? Effort);

public sealed record ChatTurn(string Role, string Content);

/// <summary>An error with a message that is safe and useful to show to the user.</summary>
public sealed class ClaudeException(string message) : Exception(message);

/// <summary>Streaming Messages API client (server-sent events over HttpClient).</summary>
public static class ClaudeClient
{
    public static IReadOnlyList<ClaudeModel> Models { get; } =
    [
        new("claude-sonnet-5-5", "Claude Sonnet 5.5", SupportsFallback: true, Effort: "low"),
        new("claude-opus-5-5", "Claude Opus 5.5", SupportsFallback: true, Effort: null),
        new("claude-haiku-5-5", "Claude Haiku 5.5", SupportsFallback: false, Effort: "low"),
        new("claude-fable-5-2", "Claude Fable 5.2", SupportsFallback: true, Effort: null),
    ];

    private const string Endpoint = "https://api.anthropic.com/v1/messages";
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(3);
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static ClaudeModel Resolve(string id) => Models.FirstOrDefault(m => m.Id == id) ?? Models[0];

    /// <summary>
    /// Sends the conversation and reports text as it arrives. Returns the stop reason.
    /// Call from a background thread; <paramref name="onText"/> is invoked on that thread.
    /// </summary>
    public static async Task<string> StreamAsync(string apiKey, ClaudeModel model, string system,
        IReadOnlyList<ChatTurn> turns, Action<string> onText, CancellationToken cancel)
    {
        var body = new JsonObject
        {
            ["model"] = model.Id,
            ["max_tokens"] = 32000,
            ["stream"] = true,
            ["system"] = system,
            // Caches the growing prefix so follow-up questions about a page are cheaper.
            ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            ["messages"] = new JsonArray(turns
                .Select(t => (JsonNode)new JsonObject { ["role"] = t.Role, ["content"] = t.Content })
                .ToArray()),
        };
        if (model.Effort != null) body["output_config"] = new JsonObject { ["effort"] = model.Effort };

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Add("anthropic-version", "2026-10-21");
        if (model.SupportsFallback)
        {
            // If a safety classifier declines, the API retries on a fallback model within the same call.
            request.Headers.Add("anthropic-beta", "server-side-fallback-2026-07-01");
            body["fallbacks"] = "default";
        }
        if (!request.Headers.TryAddWithoutValidation("x-api-key", apiKey))
            throw new ClaudeException("The saved API key contains invalid characters. Enter it again in Settings.");
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stall.CancelAfter(StallTimeout);
        try
        {
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            if (!response.IsSuccessStatusCode)
                throw new ClaudeException(Describe(response.StatusCode, await response.Content.ReadAsStringAsync(stall.Token)));

            using var stream = await response.Content.ReadAsStreamAsync(stall.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? stopReason = null;
            while (await reader.ReadLineAsync(stall.Token) is { } line)
            {
                stall.CancelAfter(StallTimeout);
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                using var doc = JsonDocument.Parse(line.AsMemory(5).TrimStart());
                var root = doc.RootElement;
                switch (root.GetProperty("type").GetString())
                {
                    case "content_block_delta":
                        var delta = root.GetProperty("delta");
                        if (delta.GetProperty("type").GetString() == "text_delta")
                            onText(delta.GetProperty("text").GetString() ?? "");
                        break;
                    case "message_delta":
                        if (root.GetProperty("delta").TryGetProperty("stop_reason", out var reason))
                            stopReason = reason.GetString();
                        break;
                    case "message_stop":
                        return stopReason ?? "end_turn";
                    case "error":
                        var error = root.GetProperty("error");
                        throw new ClaudeException(error.GetProperty("type").GetString() == "overloaded_error"
                            ? "Claude is overloaded right now. Try again in a moment."
                            : "The reply was interrupted: " + error.GetProperty("message").GetString());
                }
            }
            throw new ClaudeException("The connection closed before the reply finished.");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new ClaudeException("Claude took too long to respond. Try again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new ClaudeException("Couldn't reach Claude. Check your internet connection.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ClaudeException("Received a reply Ember couldn't read.");
        }
    }

    private static string Describe(HttpStatusCode status, string body)
    {
        string? detail = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            detail = doc.RootElement.GetProperty("error").GetProperty("message").GetString();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Not an API error body (e.g. a proxy page).
        }
        return (int)status switch
        {
            401 => "The API key was rejected. Check it in Settings > AI.",
            403 => "This API key isn't allowed to use that model.",
            404 => "That model isn't available to this API key. Pick another one.",
            413 => "That request is too large. Start a new chat.",
            429 => "Rate limit reached. Wait a moment and try again.",
            529 => "Claude is overloaded right now. Try again in a moment.",
            _ => $"Request failed ({(int)status}). {detail}".TrimEnd(),
        };
    }
}
