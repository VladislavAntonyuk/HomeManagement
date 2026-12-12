using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace HomeManagement.Application.Notifications;

/// <summary>
/// Publishes notifications to an ntfy topic as JSON, so a title and message in any language need no header encoding.
/// </summary>
public class NtfyNotificationSender(IHttpClientFactory httpClientFactory, IOptions<NtfySettings> options) : INotificationSender
{
    public const string HttpClientName = "ntfy";

    public NotificationChannels Channel => NotificationChannels.Ntfy;

    public async Task<OperationResult> SendAsync(string title, string message, CancellationToken token)
    {
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.ServerUrl)
        {
            Content = JsonContent.Create(new NtfyMessage(settings.Topic, title, message))
        };
        if (!string.IsNullOrEmpty(settings.AccessToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.AccessToken);
        }

        try
        {
            using var response = await httpClientFactory.CreateClient(HttpClientName).SendAsync(request, token);
            if (response.IsSuccessStatusCode)
            {
                return OperationResult.Success("Sent");
            }

            var error = await ReadErrorAsync(response, token);
            return OperationResult.Failure($"{(int)response.StatusCode} {error}".Trim());
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            return OperationResult.Failure(e.Message);
        }
    }

    private static async Task<string?> ReadErrorAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<NtfyError>(token))?.Error;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException || e is NotSupportedException)
        {
            return response.ReasonPhrase;
        }
    }

    private sealed record NtfyMessage(
        [property: JsonPropertyName("topic")] string Topic,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("message")] string Message);

    private sealed record NtfyError([property: JsonPropertyName("error")] string? Error);
}
