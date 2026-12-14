using System.Globalization;
using System.Net;
using System.Text.Json;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Reads the remote lock document from the dedicated Lumeed Control Firebase
/// project over the Firestore REST API. The web API key is public by design;
/// Firestore rules allow public reads and admin-only writes.
/// </summary>
public sealed class AppControlClient : IDisposable
{
    public const string DefaultProjectId = "control-app-a4535";
    public const string DefaultApiKey = "AIzaSyCvhyPgif3Kp7FVr4p4hAN9P673oTHeAnE";
    public const string DefaultCollection = "lumeed_app_control";
    public const string DefaultAppId = "pcount";

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _projectId;
    private readonly string _apiKey;
    private readonly string _collection;
    private readonly string _appId;

    public AppControlClient(
        string projectId = DefaultProjectId,
        string apiKey = DefaultApiKey,
        string? collection = null,
        string? appId = null,
        HttpClient? httpClient = null)
    {
        _projectId = projectId;
        _apiKey = apiKey;
        _collection = string.IsNullOrWhiteSpace(collection) ? DefaultCollection : collection;
        _appId = string.IsNullOrWhiteSpace(appId) ? DefaultAppId : appId;

        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient
        {
            // The per-request timeout below is deliberate; the updater uses the
            // same pattern so a stuck DNS lookup cannot hang startup.
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public async Task<AppControlFetchResult> GetStateAsync(
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            var url = BuildDocumentUrl();
            using var response = await _http.GetAsync(
                url,
                HttpCompletionOption.ResponseContentRead,
                timeout.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                // The admin has not created the document yet. Treat this as a
                // valid "unlocked" response so a missing seed cannot brick a
                // fleet, while a denied/failed request still blocks.
                return new AppControlFetchResult
                {
                    Status = AppControlFetchStatus.NotFound,
                    State = new AppControlState(),
                };
            }

            if (!response.IsSuccessStatusCode)
            {
                return Failed(
                    $"The control server returned HTTP {(int)response.StatusCode}.");
            }

            var json = await response.Content
                .ReadAsStringAsync(timeout.Token)
                .ConfigureAwait(false);

            return Parse(json);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed("The control server did not respond in time.");
        }
        catch (Exception ex)
        {
            return Failed(ex.Message);
        }
    }

    private string BuildDocumentUrl()
    {
        return "https://firestore.googleapis.com/v1/projects/" +
               Uri.EscapeDataString(_projectId) +
               "/databases/(default)/documents/" +
               Uri.EscapeDataString(_collection) +
               "/" +
               Uri.EscapeDataString(_appId) +
               "?key=" +
               Uri.EscapeDataString(_apiKey);
    }

    private static AppControlFetchResult Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Failed("The control server returned an invalid response.");
            }

            var fields = root.TryGetProperty("fields", out var fieldsElement) &&
                         fieldsElement.ValueKind == JsonValueKind.Object
                ? fieldsElement
                : default;

            var locked = fields.ValueKind == JsonValueKind.Object &&
                         fields.TryGetProperty("locked", out var lockedElement) &&
                         lockedElement.ValueKind == JsonValueKind.Object &&
                         lockedElement.TryGetProperty("booleanValue", out var lockedValue) &&
                         lockedValue.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                         lockedValue.GetBoolean();

            var state = new AppControlState
            {
                Locked = locked,
                Message = GetString(fields, "message"),
                PollSeconds = GetInt(fields, "pollSeconds"),
                UpdatedBy = GetString(fields, "updatedBy"),
                UpdatedAtUtc = ParseTimestamp(GetString(fields, "updatedAt")),
            };

            return new AppControlFetchResult
            {
                Status = AppControlFetchStatus.Success,
                State = state,
            };
        }
        catch (JsonException)
        {
            return Failed("The control server returned an invalid response.");
        }
    }

    private static string GetString(JsonElement fields, string propertyName)
    {
        if (fields.ValueKind != JsonValueKind.Object ||
            !fields.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        if (value.TryGetProperty("stringValue", out var stringValue) &&
            stringValue.ValueKind == JsonValueKind.String)
        {
            return stringValue.GetString() ?? string.Empty;
        }

        // Defensive: accept a timestampValue here too, so a future admin page
        // that writes updatedAt as a string does not break parsing.
        if (value.TryGetProperty("timestampValue", out var timestampValue) &&
            timestampValue.ValueKind == JsonValueKind.String)
        {
            return timestampValue.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static DateTimeOffset? ParseTimestamp(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    private static int? GetInt(JsonElement fields, string propertyName)
    {
        if (fields.ValueKind != JsonValueKind.Object ||
            !fields.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!value.TryGetProperty("integerValue", out var integerValue))
        {
            return null;
        }

        if (integerValue.ValueKind == JsonValueKind.String &&
            int.TryParse(
                integerValue.GetString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsedString))
        {
            return parsedString;
        }

        if (integerValue.ValueKind == JsonValueKind.Number &&
            integerValue.TryGetInt32(out var parsedNumber))
        {
            return parsedNumber;
        }

        return null;
    }

    private static AppControlFetchResult Failed(string error) => new()
    {
        Status = AppControlFetchStatus.Failed,
        Error = error,
    };

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}
