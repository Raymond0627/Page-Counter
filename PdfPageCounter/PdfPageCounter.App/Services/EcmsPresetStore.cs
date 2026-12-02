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

    public string BaseUrl { get; set; } = "https://ecmsuat.insurance.gov.ph";

    public string User { get; set; } = "Infosystem";

    public bool Use24HourToken { get; set; } = true;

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
        try
        {
            if (!File.Exists(DefaultPath))
            {
                return Array.Empty<EcmsCredentialPreset>();
            }

            var json = File.ReadAllText(DefaultPath);
            var file = JsonSerializer.Deserialize<EcmsPresetFile>(json, JsonOptions);
            return file?.Presets is { } presets
                ? presets
                : Array.Empty<EcmsCredentialPreset>();
        }
        catch
        {
            return Array.Empty<EcmsCredentialPreset>();
        }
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
