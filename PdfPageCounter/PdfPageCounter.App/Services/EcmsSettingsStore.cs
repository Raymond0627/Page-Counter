using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter_App.Services;

/// <summary>Secret ECMS values. Stored only as a DPAPI-protected blob.</summary>
public sealed class EcmsCredentials
{
    public string ApiKey { get; set; } = string.Empty;

    public string ServiceName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;
}

/// <summary>
/// Protects ECMS credentials with Windows DPAPI for the current user. A copy of
/// settings.json on another machine or user profile cannot decrypt them.
/// </summary>
public static class EcmsCredentialProtector
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string Protect(EcmsCredentials credentials)
    {
        try
        {
            var json = JsonSerializer.Serialize(credentials, JsonOptions);
            var bytes = Encoding.UTF8.GetBytes(json);
            var protectedBytes = ProtectedData.Protect(
                bytes,
                optionalEntropy: null,
                DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static EcmsCredentials Unprotect(string? cipherText)
    {
        if (string.IsNullOrWhiteSpace(cipherText))
        {
            return new EcmsCredentials();
        }

        try
        {
            var protectedBytes = Convert.FromBase64String(cipherText);
            var bytes = ProtectedData.Unprotect(
                protectedBytes,
                optionalEntropy: null,
                DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<EcmsCredentials>(
                       Encoding.UTF8.GetString(bytes),
                       JsonOptions)
                   ?? new EcmsCredentials();
        }
        catch
        {
            return new EcmsCredentials();
        }
    }
}

/// <summary>Maps between the persisted app settings and ECMS connection options.</summary>
public static class EcmsSettingsMapper
{
    public static EcmsConnectionOptions LoadOptions(AppSettings settings)
    {
        var credentials = EcmsCredentialProtector.Unprotect(settings.EcmsCredentialsCipher);
        return new EcmsConnectionOptions
        {
            BaseUrl = EcmsApiClient.NormalizeBaseUrl(settings.EcmsBaseUrl),
            ApiKey = credentials.ApiKey,
            ServiceName = credentials.ServiceName,
            Password = credentials.Password,
            ClientId = credentials.ClientId,
            User = settings.EcmsUser,
            Use24HourToken = settings.EcmsUse24HourToken,
            Cabinets = ParseCabinets(settings.EcmsCabinets),
            Concurrency = Math.Clamp(settings.EcmsConcurrency, 1, 8),
            MaxFileMb = Math.Max(1, settings.EcmsMaxFileMb),
            RequestTimeoutSeconds = Math.Max(10, settings.EcmsRequestTimeoutSeconds),
            UploadTimeoutSeconds = Math.Max(30, settings.EcmsUploadTimeoutSeconds),
            RetryWindowSeconds = Math.Clamp(settings.EcmsRetryWindowSeconds, 30, 600),
            VerifyAfterUpload = settings.EcmsVerifyAfterUpload,
            PreserveDroppedFolderName = settings.EcmsPreserveDroppedFolderName,
            AutoStartUpload = settings.EcmsAutoStartUpload,
            ReportFolder = Environment.ExpandEnvironmentVariables(settings.EcmsReportFolder ?? string.Empty),
            AutoImportReports = settings.EcmsAutoImportReports,
        };
    }

    public static void SaveOptions(AppSettings settings, EcmsConnectionOptions options)
    {
        settings.EcmsBaseUrl = EcmsApiClient.NormalizeBaseUrl(options.BaseUrl);
        settings.EcmsUser = (options.User ?? string.Empty).Trim();
        settings.EcmsCabinets = string.Join(", ", options.Cabinets);
        settings.EcmsConcurrency = Math.Clamp(options.Concurrency, 1, 8);
        settings.EcmsMaxFileMb = Math.Max(1, options.MaxFileMb);
        settings.EcmsRequestTimeoutSeconds = Math.Max(10, options.RequestTimeoutSeconds);
        settings.EcmsUploadTimeoutSeconds = Math.Max(30, options.UploadTimeoutSeconds);
        settings.EcmsRetryWindowSeconds = Math.Clamp(options.RetryWindowSeconds, 30, 600);
        settings.EcmsUse24HourToken = options.Use24HourToken;
        settings.EcmsVerifyAfterUpload = options.VerifyAfterUpload;
        settings.EcmsPreserveDroppedFolderName = options.PreserveDroppedFolderName;
        settings.EcmsAutoStartUpload = options.AutoStartUpload;
        settings.EcmsReportFolder = (options.ReportFolder ?? string.Empty).Trim();
        settings.EcmsAutoImportReports = options.AutoImportReports;
        settings.EcmsCredentialsCipher = EcmsCredentialProtector.Protect(new EcmsCredentials
        {
            ApiKey = options.ApiKey ?? string.Empty,
            ServiceName = options.ServiceName ?? string.Empty,
            Password = options.Password ?? string.Empty,
            ClientId = options.ClientId ?? string.Empty,
        });
    }

    public static List<string> ParseCabinets(string? value)
    {
        return (value ?? string.Empty)
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(cabinet => cabinet.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
