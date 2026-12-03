using System.Text.Json;

namespace PdfPageCounter_App.Services;

/// <summary>Application settings persisted to disk.</summary>
public sealed class AppSettings
{
    /// <summary>Schema version; used to run one-time migrations. 0 = pre-migration.</summary>
    public int SettingsVersion { get; set; }

    public string Theme { get; set; } = "System";

    /// <summary>Show the "Duplicate Files" summary card.</summary>
    public bool ShowDuplicateCount { get; set; } = true;

    /// <summary>Show the "Unique Pages" summary card.</summary>
    public bool ShowUniquePageCount { get; set; } = true;

    /// <summary>Show the "Duplicate Pages" summary card.</summary>
    public bool ShowDuplicatePages { get; set; } = true;

    /// <summary>Show the "Excel Files" summary card.</summary>
    public bool ShowExcelCount { get; set; } = true;

    /// <summary>Match duplicates on file name.</summary>
    public bool MatchFileName { get; set; } = true;

    /// <summary>Match duplicates on page count.</summary>
    public bool MatchPageCount { get; set; } = true;

    /// <summary>Match duplicates on file size.</summary>
    public bool MatchFileSize { get; set; } = true;

    /// <summary>Re-scan the same root automatically after isolating or reverting.</summary>
    public bool AutoRescanAfterIsolate { get; set; } = true;

    // ---------------- ECMS Drive ----------------

    /// <summary>Base URL of the ECMS server.</summary>
    public string EcmsBaseUrl { get; set; } = "https://ecms.insurance.gov.ph";

    /// <summary>User recorded in the ECMS audit trail.</summary>
    public string EcmsUser { get; set; } = "Infosystem";

    /// <summary>Comma-separated cabinets shown at the root of the remote tree.</summary>
    public string EcmsCabinets { get; set; } = "IC MANILA, Records, IC MANILA PROD";

    /// <summary>Parallel uploads (1-8).</summary>
    public int EcmsConcurrency { get; set; } = 3;

    /// <summary>Per-file size limit for uploads.</summary>
    public int EcmsMaxFileMb { get; set; } = 50;

    public int EcmsRequestTimeoutSeconds { get; set; } = 120;

    public int EcmsUploadTimeoutSeconds { get; set; } = 300;

    /// <summary>Network retry window before a file is marked failed.</summary>
    public int EcmsRetryWindowSeconds { get; set; } = 180;

    /// <summary>True = API 2 (24-hour token); false = API 1 (60-second token).</summary>
    public bool EcmsUse24HourToken { get; set; } = true;

    /// <summary>List the ECMS folder after upload to confirm the file landed.</summary>
    public bool EcmsVerifyAfterUpload { get; set; } = true;

    /// <summary>Keep the dropped folder's own name under the selected destination.</summary>
    public bool EcmsPreserveDroppedFolderName { get; set; } = true;

    /// <summary>Start uploading as soon as a drop has been scanned and planned.</summary>
    public bool EcmsAutoStartUpload { get; set; } = true;

    /// <summary>Folder where ECMS writes exception/remarks CSV reports.</summary>
    public string EcmsReportFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads");

    /// <summary>Watch <see cref="EcmsReportFolder"/> for new ECMS reports.</summary>
    public bool EcmsAutoImportReports { get; set; } = true;

    /// <summary>DPAPI-protected JSON containing the ECMS API key and password.</summary>
    public string EcmsCredentialsCipher { get; set; } = string.Empty;

    // ---------------- Updates ----------------

    /// <summary>Check the public GitHub release feed when the app starts.</summary>
    public bool CheckForUpdatesOnStartup { get; set; } = true;

    /// <summary>Last successful update check.</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>Version the user chose to postpone.</summary>
    public string SkippedUpdateVersion { get; set; } = string.Empty;

    /// <summary>When the user postponed that version.</summary>
    public DateTime? SkippedUpdateAtUtc { get; set; }
}

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON under
/// <c>%LOCALAPPDATA%\LumeedPcount\settings.json</c>. All IO failures are
/// swallowed so a missing or corrupt file can never prevent the app from
/// starting.
/// </summary>
public sealed class SettingsStore
{
    /// <summary>Current settings schema version. Bump when a migration is added.</summary>
    public const int CurrentVersion = 5;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static readonly string DefaultPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LumeedPcount", "settings.json");

    private readonly string _filePath;

    public SettingsStore(string? filePath = null) => _filePath = filePath ?? DefaultPath;

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_filePath), JsonOptions)
                       ?? new AppSettings();
            }
        }
        catch
        {
            // Corrupt or unreadable settings: fall back to defaults.
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            // Every save stamps the current schema version, so migrations run once.
            settings.SettingsVersion = CurrentVersion;
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch
        {
            // Best-effort persistence; never crash the app over settings.
        }
    }

    /// <summary>
    /// One-time migration. Settings written by an older build (SettingsVersion &lt; 1)
    /// get the three optional summary cards turned back on so all cards show after
    /// this update. Runs at most once; fresh installs (no file) are unaffected
    /// because their defaults are already all-on.
    /// </summary>
    public void Migrate()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                // No saved settings yet: nothing to migrate (defaults are all-on).
                return;
            }

            var settings = Load();
            if (settings.SettingsVersion >= CurrentVersion)
            {
                return;
            }

            if (settings.SettingsVersion < 1)
            {
                settings.ShowDuplicateCount = true;
                settings.ShowUniquePageCount = true;
                settings.ShowDuplicatePages = true;
            }

            // Schema 2 added the ECMS Drive settings. Property initialisers
            // already supply sensible defaults for a fresh install; these
            // guards repair any blank values written by an interrupted save.
            if (string.IsNullOrWhiteSpace(settings.EcmsBaseUrl))
            {
                settings.EcmsBaseUrl = "https://ecms.insurance.gov.ph";
            }

            if (string.IsNullOrWhiteSpace(settings.EcmsUser))
            {
                settings.EcmsUser = "Infosystem";
            }

            if (string.IsNullOrWhiteSpace(settings.EcmsCabinets))
            {
                settings.EcmsCabinets = "IC MANILA, Records, IC MANILA PROD";
            }

            if (settings.EcmsConcurrency is < 1 or > 8)
            {
                settings.EcmsConcurrency = 3;
            }

            if (settings.EcmsMaxFileMb <= 0)
            {
                settings.EcmsMaxFileMb = 50;
            }

            if (settings.EcmsRequestTimeoutSeconds <= 0)
            {
                settings.EcmsRequestTimeoutSeconds = 120;
            }

            if (settings.EcmsUploadTimeoutSeconds <= 0)
            {
                settings.EcmsUploadTimeoutSeconds = 300;
            }

            if (settings.EcmsRetryWindowSeconds is < 30 or > 600)
            {
                settings.EcmsRetryWindowSeconds = 180;
            }

            if (string.IsNullOrWhiteSpace(settings.EcmsReportFolder))
            {
                settings.EcmsReportFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads");
            }

            settings.SkippedUpdateVersion ??= string.Empty;
            settings.SettingsVersion = CurrentVersion;
            Save(settings);
        }
        catch
        {
            // Never block startup over a migration.
        }
    }
}
