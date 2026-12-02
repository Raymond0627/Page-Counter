using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;
using PdfPageCounter_App.Services;
using Windows.Storage.Pickers;

namespace PdfPageCounter_App.Controls;

/// <summary>Connection and behaviour settings for the ECMS Drive tab.</summary>
public sealed partial class EcmsSettingsDialog : ContentDialog
{
    private readonly SettingsStore _store = new();
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<EcmsCredentialPreset> _presets;
    private bool _loading;

    public EcmsSettingsDialog()
    {
        InitializeComponent();
        _settings = _store.Load();
        _presets = new EcmsPresetStore().Load();
        Populate(EcmsSettingsMapper.LoadOptions(_settings));
    }

    private void Populate(EcmsConnectionOptions options)
    {
        _loading = true;
        BaseUrlBox.Text = EcmsApiClient.NormalizeBaseUrl(options.BaseUrl);
        ApiKeyBox.Password = options.ApiKey;
        ServiceNameBox.Text = options.ServiceName;
        PasswordBox.Password = options.Password;
        ClientIdBox.Text = options.ClientId;
        UserBox.Text = options.User;
        CabinetsBox.Text = string.Join(", ", options.Cabinets);
        ConcurrencyBox.Value = options.Concurrency;
        MaxFileBox.Value = options.MaxFileMb;
        RequestTimeoutBox.Value = options.RequestTimeoutSeconds;
        UploadTimeoutBox.Value = options.UploadTimeoutSeconds;
        RetryWindowBox.Value = options.RetryWindowSeconds;
        VerifyToggle.IsOn = options.VerifyAfterUpload;
        PreserveToggle.IsOn = options.PreserveDroppedFolderName;
        AutoStartToggle.IsOn = options.AutoStartUpload;
        AutoImportToggle.IsOn = options.AutoImportReports;
        ReportFolderBox.Text = options.ReportFolder;
        SetTokenMode(options.Use24HourToken);
        BuildPresetItems();
        SelectMatchingPreset(options);
        _loading = false;
        UpdateTokenHint();
    }

    private void BuildPresetItems()
    {
        PresetBox.Items.Clear();
        PresetBox.Items.Add(new ComboBoxItem { Content = "Custom" });
        foreach (var preset in _presets)
        {
            PresetBox.Items.Add(new ComboBoxItem
            {
                Content = preset.Name,
                Tag = preset,
            });
        }
    }

    private void SelectMatchingPreset(EcmsConnectionOptions options)
    {
        foreach (var item in PresetBox.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is EcmsCredentialPreset preset && Matches(preset, options))
            {
                PresetBox.SelectedItem = item;
                return;
            }
        }

        // Fresh machine (no API key/password yet): show the shipped template so
        // the base URL, service, client ID and token type are prefilled.
        if (string.IsNullOrWhiteSpace(options.ApiKey) && string.IsNullOrWhiteSpace(options.Password))
        {
            foreach (var item in PresetBox.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag is EcmsCredentialPreset template &&
                    string.IsNullOrWhiteSpace(template.CredentialsCipher))
                {
                    PresetBox.SelectedItem = item;
                    return;
                }
            }
        }

        PresetBox.SelectedIndex = 0;
    }

    private static bool Matches(EcmsCredentialPreset preset, EcmsConnectionOptions options)
    {
        if (!string.Equals(preset.BaseUrl, options.BaseUrl, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(preset.User, options.User, StringComparison.OrdinalIgnoreCase) ||
            preset.Use24HourToken != options.Use24HourToken)
        {
            return false;
        }

        var credentials = preset.Credentials;
        var serviceName = string.IsNullOrWhiteSpace(preset.ServiceName)
            ? credentials.ServiceName
            : preset.ServiceName;
        var clientId = string.IsNullOrWhiteSpace(preset.ClientId)
            ? credentials.ClientId
            : preset.ClientId;

        return string.Equals(credentials.ApiKey, options.ApiKey, StringComparison.Ordinal) &&
               string.Equals(serviceName, options.ServiceName, StringComparison.Ordinal) &&
               string.Equals(credentials.Password, options.Password, StringComparison.Ordinal) &&
               string.Equals(clientId, options.ClientId, StringComparison.Ordinal);
    }

    private void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PresetBox.SelectedItem is not ComboBoxItem { Tag: EcmsCredentialPreset preset })
        {
            return;
        }

        var credentials = preset.Credentials;
        BaseUrlBox.Text = EcmsApiClient.NormalizeBaseUrl(preset.BaseUrl);
        ServiceNameBox.Text = string.IsNullOrWhiteSpace(preset.ServiceName)
            ? credentials.ServiceName
            : preset.ServiceName;
        ClientIdBox.Text = string.IsNullOrWhiteSpace(preset.ClientId)
            ? credentials.ClientId
            : preset.ClientId;
        UserBox.Text = preset.User;
        SetTokenMode(preset.Use24HourToken);

        // A built-in template has no secret fields. Do not erase a key or
        // password the user already typed when selecting it.
        if (!string.IsNullOrWhiteSpace(credentials.ApiKey))
        {
            ApiKeyBox.Password = credentials.ApiKey;
        }

        if (!string.IsNullOrWhiteSpace(credentials.Password))
        {
            PasswordBox.Password = credentials.Password;
        }

        ShowResult(InfoBarSeverity.Informational, "Preset loaded: " + preset.Name);
    }

    private void TokenModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
        {
            UpdateTokenHint();
        }
    }

    private void SetTokenMode(bool use24HourToken)
    {
        TokenModeBox.SelectedIndex = use24HourToken ? 0 : 1;
    }

    private bool ReadTokenMode()
    {
        var tag = (TokenModeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return !string.Equals(tag, "60", StringComparison.Ordinal);
    }

    private void UpdateTokenHint()
    {
        TokenHint.Text = ReadTokenMode()
            ? "The 24-hour token is cached and refreshed automatically. Recommended for folder batches."
            : "The 60-second token expires quickly. The app refreshes it, but large batches may be slower or hit token errors.";
    }

    private EcmsConnectionOptions ReadOptions()
    {
        return new EcmsConnectionOptions
        {
            BaseUrl = EcmsApiClient.NormalizeBaseUrl(BaseUrlBox.Text),
            ApiKey = ApiKeyBox.Password,
            ServiceName = ServiceNameBox.Text.Trim(),
            Password = PasswordBox.Password,
            ClientId = ClientIdBox.Text.Trim(),
            User = string.IsNullOrWhiteSpace(UserBox.Text) ? "Infosystem" : UserBox.Text.Trim(),
            Use24HourToken = ReadTokenMode(),
            Cabinets = EcmsSettingsMapper.ParseCabinets(CabinetsBox.Text),
            Concurrency = ReadInt(ConcurrencyBox.Value, 3, 1, 8),
            MaxFileMb = ReadInt(MaxFileBox.Value, 50, 1, 4096),
            RequestTimeoutSeconds = ReadInt(RequestTimeoutBox.Value, 120, 10, 600),
            UploadTimeoutSeconds = ReadInt(UploadTimeoutBox.Value, 300, 30, 3600),
            RetryWindowSeconds = ReadInt(RetryWindowBox.Value, 180, 30, 600),
            VerifyAfterUpload = VerifyToggle.IsOn,
            PreserveDroppedFolderName = PreserveToggle.IsOn,
            AutoStartUpload = AutoStartToggle.IsOn,
            AutoImportReports = AutoImportToggle.IsOn,
            ReportFolder = ReportFolderBox.Text.Trim(),
        };
    }

    private static int ReadInt(double value, int fallback, int minimum, int maximum)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return fallback;
        }

        return Math.Clamp((int)Math.Round(value), minimum, maximum);
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var options = ReadOptions();
        if (!Validate(options, out var error))
        {
            args.Cancel = true;
            ShowResult(InfoBarSeverity.Error, error);
            return;
        }

        EcmsSettingsMapper.SaveOptions(_settings, options);
        _store.Save(_settings);
        ShowResult(InfoBarSeverity.Success, "ECMS settings saved.");
    }

    private async void OnSecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // Test without closing the dialog.
        args.Cancel = true;
        var options = ReadOptions();
        if (!Validate(options, out var error))
        {
            ShowResult(InfoBarSeverity.Error, error);
            return;
        }

        ShowResult(InfoBarSeverity.Informational, "Testing connection…");
        try
        {
            using var client = new EcmsApiClient(options);
            var result = await client.TestConnectionAsync(CancellationToken.None);
            ShowResult(
                result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                result.Message);
        }
        catch (Exception ex)
        {
            ShowResult(InfoBarSeverity.Error, ex.Message);
        }
    }

    private static bool Validate(EcmsConnectionOptions options, out string error)
    {
        if (string.IsNullOrWhiteSpace(options.BaseUrl) ||
            !Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _))
        {
            error = "Enter a valid ECMS base URL (for example https://ecmsuat.insurance.gov.ph).";
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            error = "Enter the ECMS API key.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.ServiceName))
        {
            error = "Enter the ECMS service name.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.Password))
        {
            error = "Enter the ECMS service password.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.ClientId))
        {
            error = "Enter the ECMS client ID.";
            return false;
        }

        if (options.Cabinets.Count == 0)
        {
            error = "Enter at least one cabinet, for example: IC MANILA, Records.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private void ShowResult(InfoBarSeverity severity, string message)
    {
        ResultBar.Severity = severity;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
    }

    private async void BrowseReportFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            ReportFolderBox.Text = folder.Path;
        }
    }
}
