using System.Text.Json;
using System.Text.Json.Serialization;

namespace PdfPageCounter_App.Services;

/// <summary>
/// A locally stored credential preset. The secret fields are DPAPI-protected;
/// only the label and connection shape are plaintext. Presets live under
/// %LOCALAPPDATA% and are never part of the source tree or installer.
/// </summary>
public sealed class EcmsCredentialPreset
{
    public string Name { get; set; } = string.Empty;

    public string BaseUrl { get; set; } = "https://ecms.insurance.gov.ph";

    public string User { get; set; } = "Infosystem";

    public bool Use24HourToken { get; set; } = true;

    /// <summary>Non-secret service name for a built-in template (optional).</summary>
    public string? ServiceName { get; set; }

    /// <summary>Non-secret client ID for a built-in template (optional).</summary>
    public string? ClientId { get; set; }

    public string CredentialsCipher { get; set; } = string.Empty;

    [JsonIgnore]
    public EcmsCredentials Credentials => EcmsCredentialProtector.Unprotect(CredentialsCipher);
}

/// <summary>Loads credential presets from the current user's profile.</summary>
public sealed class EcmsPresetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LumeedPcount",
        "ecms-presets.json");

    public IReadOnlyList<EcmsCredentialPreset> Load()
    {
        var presets = new List<EcmsCredentialPreset>();
        try
        {
            if (File.Exists(DefaultPath))
            {
                var json = File.ReadAllText(DefaultPath);
                var file = JsonSerializer.Deserialize<EcmsPresetFile>(json, JsonOptions);
                if (file?.Presets is { } loaded)
                {
                    presets.AddRange(loaded);
                }
            }
        }
        catch
        {
            // A corrupt preset file must not prevent the settings dialog from opening.
        }

        // This template is non-secret and ships with the app so a fresh machine
        // gets the correct production base URL, service name and token type.
        var template = new EcmsCredentialPreset
        {
            Name = "ECMS Production — pcountsystem (24-hour token)",
            BaseUrl = "https://ecms.insurance.gov.ph",
            User = "Infosystem",
            Use24HourToken = true,
            ServiceName = "pcountsystem",
            ClientId = "1",
            CredentialsCipher = string.Empty,
        };
        if (!presets.Any(preset => string.Equals(preset.Name, template.Name, StringComparison.OrdinalIgnoreCase)))
        {
            presets.Add(template);
        }

        return presets;
    }

    public void Save(IReadOnlyList<EcmsCredentialPreset> presets)
    {
        try
        {
            var directory = Path.GetDirectoryName(DefaultPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var file = new EcmsPresetFile { Presets = presets.ToList() };
            File.WriteAllText(DefaultPath, JsonSerializer.Serialize(file, JsonOptions));
        }
        catch
        {
            // Presets are optional; settings remain usable without them.
        }
    }

    private sealed class EcmsPresetFile
    {
        public List<EcmsCredentialPreset> Presets { get; set; } = new();
    }
}
