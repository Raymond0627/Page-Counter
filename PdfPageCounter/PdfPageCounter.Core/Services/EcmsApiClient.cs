using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// HTTP client for the ECMS DMS API. The logic mirrors the proven ECMS Drive
/// server: a cached 24-hour token, form/JSON/multipart requests, and tolerant
/// parsing because ECMS returns HTTP 200 even for logical failures and often
/// wraps single objects in an array.
/// </summary>
public sealed class EcmsApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly string[] ApiPathMarkers =
    [
        "/TokenApi",
        "/ViewDocumentApi",
        "/UploadApi",
        "/CreateApi",
        "/DeleteApi",
        "/DownloadApi",
        "/MoveApi",
        "/SearchApi",
        "/DataEntryApi",
        "/DocumentSet",
        "/GroupsApi",
        "/UserCreationApi",
        "/workflowApi",
        "/MasterDataEntryApi",
        "/AuthenticateApi",
        "/DocumentTypeAPI",
    ];

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    private string? _token;
    private DateTime _tokenExpiresUtc;

    public EcmsApiClient(EcmsConnectionOptions options, HttpClient? httpClient = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient();
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public EcmsConnectionOptions Options { get; }

    // --------------------------------------------------------------------
    // Token
    // --------------------------------------------------------------------

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(_token) && DateTime.UtcNow < _tokenExpiresUtc)
        {
            return _token!;
        }

        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(_token) && DateTime.UtcNow < _tokenExpiresUtc)
            {
                return _token!;
            }

            var query = new StringBuilder();
            query.Append("api_key=").Append(Uri.EscapeDataString(Options.ApiKey));
            query.Append("&service_name=").Append(Uri.EscapeDataString(Options.ServiceName));
            query.Append("&password=").Append(Uri.EscapeDataString(Options.Password));
            query.Append("&client_id=").Append(Uri.EscapeDataString(Options.ClientId));

            var tokenPath = Options.Use24HourToken
                ? "/TokenApi/generateTokenTwentyFourHours"
                : "/TokenApi/genrateToken";
            var url = BuildUrl(tokenPath) + "?" + query;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            var body = await SendRawAsync(request, TimeSpan.FromSeconds(Options.RequestTimeoutSeconds), cancellationToken)
                .ConfigureAwait(false);
            var root = ParseJson(body, "token");
            var row = PickRow(root);

            if (!IsSuccess(row))
            {
                throw new EcmsApiException(GetReason(row) is { Length: > 0 } reason
                    ? reason
                    : "Could not obtain an ECMS token.");
            }

            var token = GetString(row, "token");
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new EcmsApiException("ECMS returned a successful token response without a token.");
            }

            var expiresIn = GetInt(row, "expires_in");
            if (expiresIn <= 0)
            {
                expiresIn = 86400;
            }

            _token = token;
            _tokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn - 300));
            return token;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EcmsApiException("The ECMS token request timed out.");
        }
        catch (HttpRequestException ex)
        {
            throw new EcmsApiException($"Could not reach ECMS: {ex.Message}", ex);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    /// <summary>Forgets the cached token so the next call gets a fresh one.</summary>
    public void InvalidateToken()
    {
        _token = null;
        _tokenExpiresUtc = DateTime.MinValue;
    }

    // --------------------------------------------------------------------
    // Folder listing / creation
    // --------------------------------------------------------------------

    public async Task<IReadOnlyList<EcmsFolderEntry>> ListFolderAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var normalized = EcmsPath.Normalize(path);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("A folder path is required.", nameof(path));
        }

        var row = await CallWithTokenAsync(async (token, ct) =>
        {
            var body = JsonSerializer.Serialize(new
            {
                token,
                path = normalized,
                user = Options.User,
            });

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                BuildUrl("/ViewDocumentApi/ListOfFolderDocumentsApi"))
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

            var raw = await SendRawAsync(request, TimeSpan.FromSeconds(Options.RequestTimeoutSeconds), ct)
                .ConfigureAwait(false);
            return ParseJson(raw, "folder listing");
        }, cancellationToken).ConfigureAwait(false);

        if (!IsSuccess(row))
        {
            var reason = GetReason(row);
            if (reason.Contains("no folders or documents", StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("no documents found", StringComparison.OrdinalIgnoreCase))
            {
                return Array.Empty<EcmsFolderEntry>();
            }

            throw new EcmsApiException(reason.Length > 0 ? reason : "Could not list the ECMS folder.");
        }

        if (!TryGetProperty(row, "Folder And Document List", out var list) ||
            list.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<EcmsFolderEntry>();
        }

        var entries = new List<EcmsFolderEntry>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            entries.Add(new EcmsFolderEntry
            {
                Rank = GetInt(item, "Rank"),
                ListType = GetString(item, "LIST_TYPE"),
                Id = GetLong(item, "ID"),
                Name = GetString(item, "NAME"),
                CreatedDate = GetString(item, "CREATED_DATE"),
                CreatedTime = GetString(item, "CREATED_TIME"),
                Category = GetString(item, "CATEGORY"),
                CreatedName = GetString(item, "CREATED_NAME"),
                DataEntryStatus = GetString(item, "DATA_ENTRY_STATUS"),
                Size = GetString(item, "SIZE"),
                PageCount = GetString(item, "PAGE_COUNT"),
                DataType = GetString(item, "DATATYPE"),
            });
        }

        return entries;
    }

    public async Task<EcmsFolderResult> EnsureFolderAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var normalized = EcmsPath.Normalize(path);
        if (normalized.Length == 0)
        {
            return new EcmsFolderResult { Success = false, Message = "A folder path is required." };
        }

        var row = await CallWithTokenAsync(async (token, ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BuildUrl("/CreateApi/folders"))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["token"] = token,
                    ["user"] = Options.User,
                    ["path"] = normalized,
                }),
            };

            var raw = await SendRawAsync(request, TimeSpan.FromSeconds(Options.RequestTimeoutSeconds), ct)
                .ConfigureAwait(false);
            return ParseJson(raw, "folder creation");
        }, cancellationToken).ConfigureAwait(false);

        if (IsSuccess(row))
        {
            return new EcmsFolderResult
            {
                Success = true,
                Path = normalized,
                Message = GetString(row, "filepath", "message") is { Length: > 0 } message
                    ? message
                    : "Folder created.",
            };
        }

        var reason = GetReason(row);
        if (reason.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            return new EcmsFolderResult
            {
                Success = true,
                AlreadyExisted = true,
                Path = normalized,
                Message = reason,
            };
        }

        return new EcmsFolderResult
        {
            Success = false,
            Path = normalized,
            Message = reason.Length > 0 ? reason : "Folder creation failed.",
        };
    }

    // --------------------------------------------------------------------
    // Upload
    // --------------------------------------------------------------------

    public async Task<EcmsDeleteResult> DeleteDocumentAsync(
        string folderPath,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        var normalizedFolder = EcmsPath.Normalize(folderPath);
        if (normalizedFolder.Length == 0 || string.IsNullOrWhiteSpace(fileName))
        {
            return new EcmsDeleteResult
            {
                Success = false,
                Reason = "A folder path and filename are required.",
            };
        }

        var token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
        var response = await SendDeleteAsync(
            token, normalizedFolder, fileName, cancellationToken).ConfigureAwait(false);

        if (!response.Success && IsTokenError(response.Reason))
        {
            InvalidateToken();
            token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
            response = await SendDeleteAsync(
                token, normalizedFolder, fileName, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    private async Task<EcmsDeleteResult> SendDeleteAsync(
        string token,
        string folderPath,
        string fileName,
        CancellationToken cancellationToken)
    {
        var parameters = JsonSerializer.Serialize(new
        {
            token,
            path = folderPath,
            file = fileName,
            user_name = Options.User,
        });

        var url = BuildUrl("/DeleteApi/document") + "?params=" + Uri.EscapeDataString(parameters);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        var raw = await SendRawAsync(
            request,
            TimeSpan.FromSeconds(Options.RequestTimeoutSeconds),
            cancellationToken).ConfigureAwait(false);

        if (!LooksLikeJson(raw))
        {
            throw new EcmsApiException(
                $"ECMS returned a non-JSON response while deleting {fileName}: {Snippet(raw)}");
        }

        var root = ParseJson(raw, "delete");
        var row = PickRow(root);
        return new EcmsDeleteResult
        {
            Success = IsSuccess(row),
            Message = GetString(row, "message"),
            Reason = GetReason(row),
            RawResponse = Snippet(raw, 4000),
        };
    }

    public async Task<EcmsUploadResponse> UploadAsync(
        string folderPath,
        string filePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("The source PDF no longer exists.", filePath);
        }

        var normalizedFolder = EcmsPath.Normalize(folderPath);
        var fileName = Path.GetFileName(filePath);
        var token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
        var response = await SendUploadAsync(
            token, normalizedFolder, filePath, fileName, progress, cancellationToken).ConfigureAwait(false);

        if (!response.Success && IsTokenError(response.Reason))
        {
            InvalidateToken();
            token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
            response = await SendUploadAsync(
                token, normalizedFolder, filePath, fileName, progress, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    private async Task<EcmsUploadResponse> SendUploadAsync(
        string token,
        string folderPath,
        string filePath,
        string fileName,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "token");
        form.Add(new StringContent(folderPath), "path");
        form.Add(new StringContent("No"), "update_and_automate_data_entry");

        using var fileContent = new ProgressStreamContent(filePath, progress);
        form.Add(fileContent, "filename", fileName);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUrl("/UploadApi/MetadataDocument"))
        {
            Content = form,
        };
        request.Headers.ExpectContinue = false;

        var raw = await SendRawAsync(request, TimeSpan.FromSeconds(Options.UploadTimeoutSeconds), cancellationToken)
            .ConfigureAwait(false);

        if (!LooksLikeJson(raw))
        {
            throw new EcmsApiException(
                $"ECMS returned a non-JSON response while uploading {fileName}: {Snippet(raw)}");
        }

        var root = ParseJson(raw, "upload");
        var row = PickRow(root);
        var success = IsSuccess(row);
        var reason = GetReason(row);
        var message = GetString(row, "message");
        var warning = success &&
                      (reason.Contains("could not be classified", StringComparison.OrdinalIgnoreCase) ||
                       reason.Contains("not match any trained", StringComparison.OrdinalIgnoreCase) ||
                       reason.Contains("no matching document type", StringComparison.OrdinalIgnoreCase) ||
                       message.Contains("could not be classified", StringComparison.OrdinalIgnoreCase) ||
                       message.Contains("not match any trained", StringComparison.OrdinalIgnoreCase) ||
                       message.Contains("no matching document type", StringComparison.OrdinalIgnoreCase))
            ? (reason.Length > 0 ? reason : message)
            : string.Empty;

        return new EcmsUploadResponse
        {
            Success = success,
            AlreadyExists = !success && reason.Contains("already exists", StringComparison.OrdinalIgnoreCase),
            Reason = reason,
            Message = message.Length > 0 ? message : reason,
            Warning = warning,
            RawResponse = Snippet(raw, 4000),
        };
    }

    // --------------------------------------------------------------------
    // Connection test
    // --------------------------------------------------------------------

    public async Task<EcmsTestResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await GetTokenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new EcmsTestResult { Success = false, Message = ex.Message };
        }

        var cabinets = Options.Cabinets
            .Where(cabinet => !string.IsNullOrWhiteSpace(cabinet))
            .Select(EcmsPath.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (cabinets.Count == 0)
        {
            return new EcmsTestResult
            {
                Success = true,
                Message = "Token obtained. No cabinets are configured yet.",
            };
        }

        var failures = new List<string>();
        var found = 0;
        foreach (var cabinet in cabinets)
        {
            try
            {
                var entries = await ListFolderAsync(cabinet, cancellationToken).ConfigureAwait(false);
                found++;
                _ = entries;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{cabinet}: {ex.Message}");
            }
        }

        if (found == 0)
        {
            return new EcmsTestResult
            {
                Success = false,
                Message = "Token obtained, but no configured cabinet could be opened. " +
                          string.Join(" | ", failures),
                FoldersTested = cabinets.Count,
            };
        }

        return new EcmsTestResult
        {
            Success = true,
            Message = failures.Count == 0
                ? $"Token obtained. Opened {found:N0} cabinet(s)."
                : $"Token obtained. Opened {found:N0}/{cabinets.Count:N0} cabinet(s). " +
                  string.Join(" | ", failures),
            FoldersTested = cabinets.Count,
            FoldersFound = found,
        };
    }

    // --------------------------------------------------------------------
    // Helpers
    // --------------------------------------------------------------------

    private async Task<JsonElement> CallWithTokenAsync(
        Func<string, CancellationToken, Task<JsonElement>> call,
        CancellationToken cancellationToken)
    {
        var token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
        var row = await call(token, cancellationToken).ConfigureAwait(false);

        if (!IsSuccess(row))
        {
            var reason = GetReason(row);
            if (IsTokenError(reason))
            {
                InvalidateToken();
                token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
                row = await call(token, cancellationToken).ConfigureAwait(false);
            }
        }

        return row;
    }

    private string BuildUrl(string relativePath)
    {
        var baseUrl = NormalizeBaseUrl(Options.BaseUrl);
        if (baseUrl.Length == 0)
        {
            throw new EcmsApiException("The ECMS base URL is not configured.");
        }

        return baseUrl + relativePath;
    }

    /// <summary>
    /// Accepts a base URL or a pasted API endpoint and returns the server root.
    /// For example, "https://ecms.insurance.gov.ph/TokenApi/generateToken..."
    /// becomes "https://ecms.insurance.gov.ph".
    /// </summary>
    public static string NormalizeBaseUrl(string? baseUrl)
    {
        var value = (baseUrl ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return string.Empty;
        }

        foreach (var marker in ApiPathMarkers)
        {
            var index = value.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index > 0)
            {
                value = value[..index];
                break;
            }
        }

        return value.TrimEnd('/');
    }

    private async Task<string> SendRawAsync(
        HttpRequestMessage request,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            using var response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                timeoutCts.Token).ConfigureAwait(false);

            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode && string.IsNullOrWhiteSpace(body))
            {
                throw new EcmsApiException($"ECMS returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            return body;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EcmsApiException($"The ECMS request timed out after {timeout.TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new EcmsApiException($"Could not reach ECMS: {ex.Message}", ex);
        }
    }

    private static JsonElement ParseJson(string body, string operation)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new EcmsApiException(
                $"ECMS returned a non-JSON response during {operation}: {Snippet(body)}");
        }
    }

    private static JsonElement PickRow(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                return item;
            }

            return default;
        }

        return root;
    }

    private static bool IsSuccess(JsonElement row) =>
        row.ValueKind == JsonValueKind.Object &&
        string.Equals(GetString(row, "status"), "Success", StringComparison.OrdinalIgnoreCase);

    private static bool IsTokenError(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return text.Contains("token", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("expired", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("unauthorised", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("invalid session", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetReason(JsonElement row)
    {
        foreach (var name in new[] { "final_reason", "reason", "message", "filepath", "error" })
        {
            var value = GetString(row, name);
            if (value.Length > 0)
            {
                return value;
            }
        }

        return string.Empty;
    }

    private static string GetString(JsonElement row, params string[] names)
    {
        if (row.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        foreach (var name in names)
        {
            if (!TryGetProperty(row, name, out var value))
            {
                continue;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? string.Empty,
                JsonValueKind.Number => value.ToString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => string.Empty,
            };
        }

        return string.Empty;
    }

    private static int GetInt(JsonElement row, string name)
    {
        var text = GetString(row, name);
        return int.TryParse(text, out var value) ? value : 0;
    }

    private static long GetLong(JsonElement row, string name)
    {
        var text = GetString(row, name);
        return long.TryParse(text, out var value) ? value : 0;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }

        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        var target = NormalizeKey(name);
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(NormalizeKey(property.Name), target, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string NormalizeKey(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString();
    }

    private static bool LooksLikeJson(string body)
    {
        var trimmed = body.TrimStart();
        return trimmed.StartsWith('{') || trimmed.StartsWith('[');
    }

    private static string Snippet(string body, int maxLength = 240)
    {
        var text = (body ?? string.Empty).Trim().Replace('\r', ' ').Replace('\n', ' ');
        return text.Length <= maxLength ? text : text[..maxLength] + "…";
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }

        _tokenLock.Dispose();
    }

    /// <summary>
    /// Streams a file into the multipart request while reporting upload
    /// progress. Used for the file part of API 3.
    /// </summary>
    private sealed class ProgressStreamContent : HttpContent
    {
        private readonly string _filePath;
        private readonly IProgress<double>? _progress;

        public ProgressStreamContent(string filePath, IProgress<double>? progress)
        {
            _filePath = filePath;
            _progress = progress;
            Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await using var file = new FileStream(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            var length = Math.Max(1, file.Length);
            var buffer = new byte[81920];
            long sent = 0;
            int read;
            while ((read = await file.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                sent += read;
                _progress?.Report(Math.Min(99.0, sent * 100.0 / length));
            }

            _progress?.Report(100);
        }

        protected override bool TryComputeLength(out long length)
        {
            try
            {
                length = new FileInfo(_filePath).Length;
                return true;
            }
            catch
            {
                length = 0;
                return false;
            }
        }
    }
}
