using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

public enum LicenseLocation
{
    ThisDevice,
    LocalNetwork,
    Server
}

public sealed record PgServerDetails(
    string Host,
    int Port,
    string Database,
    string Username,
    string Password,
    LicenseLocation LicenseLocation,
    string LicenseNetworkName = "",
    string LicenseNetworkPassword = "",
    string LicenseServerHost = "",
    int LicenseServerPort = 443,
    string LicenseServerUsername = "",
    string LicenseServerPassword = "");

/// <summary>
/// Compact external PostgreSQL connection editor. The common path has
/// three inputs: server address, database name, and password. Username
/// remains configurable under advanced login settings.
/// </summary>
public sealed class PgServerDetailsWin : BaseWin
{
    private readonly string _languageCode;
    private readonly TextBox _address = new();
    private readonly TextBox _database = new();
    private readonly PasswordBox _password = new();
    private readonly TextBox _username = new();
    private readonly TextBlock _status = new();
    private readonly Button _test = new();
    private readonly Button _save = new();
    private readonly CheckBox _licenseThisDevice = new();
    private readonly CheckBox _licenseLocalNetwork = new();
    private readonly CheckBox _licenseServer = new();
    private readonly TextBox _licenseNetworkName = new();
    private readonly PasswordBox _licenseNetworkPassword = new();
    private readonly TextBox _licenseServerAddress = new();
    private readonly TextBox _licenseServerUsername = new();
    private readonly PasswordBox _licenseServerPassword = new();
    private readonly StackPanel _licenseNetworkFields = new();
    private readonly StackPanel _licenseServerFields = new();

    public PgServerDetails? Details { get; private set; }

    public PgServerDetailsWin(
        string languageCode,
        string host,
        int port,
        string database,
        string username,
        string password,
        LicenseLocation licenseLocation = LicenseLocation.ThisDevice,
        PgServerDetails? existingLicenseSettings = null) : base(false)
    {
        _languageCode = string.IsNullOrWhiteSpace(languageCode) ? "en" : languageCode;
        Title = W("Messages.PgServerDetailsTitle", "PostgreSQL server details");
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        LangDirSv.ApplyToWindow(this, _languageCode);
        VisuId.ApplyWindow(this);

        _address.Text = FormatAddress(host, port);
        _database.Text = database ?? string.Empty;
        _password.Password = password ?? string.Empty;
        _username.Text = string.IsNullOrWhiteSpace(username) ? "postgres" : username;
        if (existingLicenseSettings is not null)
        {
            _licenseNetworkName.Text = existingLicenseSettings.LicenseNetworkName;
            _licenseNetworkPassword.Password = existingLicenseSettings.LicenseNetworkPassword;
            _licenseServerAddress.Text = FormatLicenseServerAddress(
                existingLicenseSettings.LicenseServerHost,
                existingLicenseSettings.LicenseServerPort);
            _licenseServerUsername.Text = existingLicenseSettings.LicenseServerUsername;
            _licenseServerPassword.Password = existingLicenseSettings.LicenseServerPassword;
        }

        var root = new Grid { Margin = new Thickness(16) };
        for (var row = 0; row < 8; row++)
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddField(root, 0, W("Fields.lblPgHost", "Server address *"), _address,
            W("Messages.PgServerAddressHint", "Enter a host name or IP address. You may include :port; the default is 5432."));
        AddField(root, 1, W("Fields.lblPgDatabase", "Database name *"), _database, null);
        AddField(root, 2, W("Fields.lblPgPassword", "Password"), _password, null);

        var licensePanel = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
        licensePanel.Children.Add(new TextBlock
        {
            Text = W("Messages.LicenseLocationQuestion", "Where should this license be used?"),
            Margin = new Thickness(0, 0, 0, 6),
            FontWeight = FontWeights.SemiBold
        });
        var licenseChoices = new WrapPanel();
        ConfigureLicenseChoice(_licenseThisDevice, "Messages.LicenseThisDevice", "This device", LicenseLocation.ThisDevice);
        ConfigureLicenseChoice(_licenseLocalNetwork, "Messages.LicenseLocalNetwork", "Local network", LicenseLocation.LocalNetwork);
        ConfigureLicenseChoice(_licenseServer, "Messages.LicenseServer", "Server", LicenseLocation.Server);
        licenseChoices.Children.Add(_licenseThisDevice);
        licenseChoices.Children.Add(_licenseLocalNetwork);
        licenseChoices.Children.Add(_licenseServer);
        licensePanel.Children.Add(licenseChoices);
        switch (licenseLocation)
        {
            case LicenseLocation.LocalNetwork:
                _licenseLocalNetwork.IsChecked = true;
                break;
            case LicenseLocation.Server:
                _licenseServer.IsChecked = true;
                break;
            default:
                _licenseThisDevice.IsChecked = true;
                break;
        }
        Grid.SetRow(licensePanel, 3);
        root.Children.Add(licensePanel);

        _licenseNetworkFields.Margin = new Thickness(0, 2, 0, 8);
        AddField(_licenseNetworkFields, 0,
            W("Messages.LicenseNetworkName", "License network / service name *"),
            _licenseNetworkName,
            W("Messages.LicenseNetworkNameHint", "The ShouTech license service name, not the Wi-Fi network name."));
        AddField(_licenseNetworkFields, 1,
            W("Messages.LicenseServicePassword", "License service password"),
            _licenseNetworkPassword,
            W("Messages.LicenseServicePasswordHint", "Use the credential issued for the ShouTech license service. Never enter a Wi-Fi password."));
        _licenseNetworkFields.Visibility = Visibility.Collapsed;
        Grid.SetRow(_licenseNetworkFields, 4);
        root.Children.Add(_licenseNetworkFields);

        _licenseServerFields.Margin = new Thickness(0, 2, 0, 8);
        AddField(_licenseServerFields, 0,
            W("Messages.LicenseServerAddress", "License server address *"),
            _licenseServerAddress,
            W("Messages.LicenseServerAddressHint", "Enter the license service DNS name or IP address, optionally followed by :port. The default port is 443."));
        AddField(_licenseServerFields, 1,
            W("Messages.LicenseServerUsername", "Authentication user"),
            _licenseServerUsername,
            null);
        AddField(_licenseServerFields, 2,
            W("Messages.LicenseServerPassword", "Authentication password"),
            _licenseServerPassword,
            W("Messages.LicenseServerTlsHint", "Server identity and TLS certificate must be verified before a license can be accepted."));
        _licenseServerFields.Visibility = Visibility.Collapsed;
        Grid.SetRow(_licenseServerFields, 4);
        root.Children.Add(_licenseServerFields);
        UpdateLicenseFieldsVisibility();

        var advanced = new Expander
        {
            Header = W("Messages.PgAdvancedLogin", "Advanced login settings"),
            Margin = new Thickness(0, 4, 0, 4),
            IsExpanded = false
        };
        var advancedPanel = new StackPanel();
        var usernameLabel = new TextBlock
        {
            Text = W("Fields.lblPgUsername", "User name *"),
            Margin = new Thickness(0, 4, 0, 2)
        };
        _username.MinHeight = 28;
        advancedPanel.Children.Add(usernameLabel);
        advancedPanel.Children.Add(_username);
        advanced.Content = advancedPanel;
        Grid.SetRow(advanced, 5);
        root.Children.Add(advanced);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 8, 0, 8);
        _status.Foreground = SystemColors.GrayTextBrush;
        Grid.SetRow(_status, 6);
        root.Children.Add(_status);

        var buttons = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _test.Content = W("Buttons.TestConnection", "Test connection");
        _test.MinWidth = 112;
        _test.Margin = new Thickness(4, 0, 4, 0);
        _test.Click += async (_, _) => await TestConnectionAsync();
        Grid.SetColumn(_test, 1);
        buttons.Children.Add(_test);

        _save.Content = W("Buttons.Save", "Save");
        _save.MinWidth = 88;
        _save.Margin = new Thickness(4, 0, 4, 0);
        _save.IsDefault = true;
        _save.Click += (_, _) => SaveDetails();
        Grid.SetColumn(_save, 2);
        buttons.Children.Add(_save);

        var cancel = new Button
        {
            Content = W("Buttons.Cancel", "Cancel"),
            MinWidth = 88,
            Margin = new Thickness(4, 0, 4, 0),
            IsCancel = true
        };
        Grid.SetColumn(cancel, 3);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 7);
        root.Children.Add(buttons);

        Content = root;
        Loaded += (_, _) => _address.Focus();
    }

    private void ConfigureLicenseChoice(CheckBox control, string key, string fallback, LicenseLocation location)
    {
        control.Content = W(key, fallback);
        control.Margin = new Thickness(0, 0, 18, 4);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Checked += (_, _) =>
        {
            if (!control.IsChecked.GetValueOrDefault())
                return;

            if (!ReferenceEquals(control, _licenseThisDevice)) _licenseThisDevice.IsChecked = false;
            if (!ReferenceEquals(control, _licenseLocalNetwork)) _licenseLocalNetwork.IsChecked = false;
            if (!ReferenceEquals(control, _licenseServer)) _licenseServer.IsChecked = false;
            UpdateLicenseFieldsVisibility();
        };
        control.Unchecked += (_, _) =>
        {
            if (_licenseThisDevice.IsChecked != true &&
                _licenseLocalNetwork.IsChecked != true &&
                _licenseServer.IsChecked != true)
                control.IsChecked = true;
            UpdateLicenseFieldsVisibility();
        };
        control.Tag = location;
    }

    private LicenseLocation SelectedLicenseLocation =>
        _licenseLocalNetwork.IsChecked == true
            ? LicenseLocation.LocalNetwork
            : _licenseServer.IsChecked == true
                ? LicenseLocation.Server
                : LicenseLocation.ThisDevice;

    private void UpdateLicenseFieldsVisibility()
    {
        _licenseNetworkFields.Visibility = SelectedLicenseLocation == LicenseLocation.LocalNetwork
            ? Visibility.Visible
            : Visibility.Collapsed;
        _licenseServerFields.Visibility = SelectedLicenseLocation == LicenseLocation.Server
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void AddField(Panel root, int row, string label, Control field, string? hint)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 3) });
        field.MinHeight = 28;
        panel.Children.Add(field);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            panel.Children.Add(new TextBlock
            {
                Text = hint,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
                FontSize = 11,
                Foreground = SystemColors.GrayTextBrush
            });
        }
        Grid.SetRow(panel, row);
        root.Children.Add(panel);
    }

    private async System.Threading.Tasks.Task TestConnectionAsync()
    {
        if (!TryReadDetails(out var details, out var error))
        {
            _status.Text = error;
            return;
        }

        _test.IsEnabled = false;
        _save.IsEnabled = false;
        _status.Text = W("Messages.PgTesting", "Testing connection...");
        try
        {
            var willCreate = await PgConn.TestConnectionAsync(
                details.Host, details.Port, details.Database, details.Username, details.Password);
            _status.Text = willCreate
                ? W("Messages.PgTestWillCreate", "Connection succeeded. The database will be created.")
                : W("Messages.PgTestOk", "Connection succeeded.");
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "PgServerDetailsWin.TestConnection");
            _status.Text = ex.Code == ErrorCodes.PostgresAuthFailed
                ? W("Messages.PgAuthFailed", "PostgreSQL sign-in failed. Check the user name and password.")
                : W("Messages.PgTestFailed", "Could not connect to the PostgreSQL server.");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PgServerDetailsWin.TestConnection");
            _status.Text = W("Messages.PgTestFailed", "Could not connect to the PostgreSQL server.");
        }
        finally
        {
            _test.IsEnabled = true;
            _save.IsEnabled = true;
        }
    }

    private void SaveDetails()
    {
        if (!TryReadDetails(out var details, out var error))
        {
            _status.Text = error;
            return;
        }

        Details = details;
        DialogResult = true;
    }

    private bool TryReadDetails(out PgServerDetails details, out string error)
    {
        details = null!;
        error = string.Empty;
        if (!TryParseAddress(_address.Text, out var host, out var port))
        {
            error = W("Messages.PgServerAddressInvalid", "Enter a valid server address and port.");
            return false;
        }

        var database = _database.Text.Trim();
        var username = _username.Text.Trim();
        if (!PgConn.HasSettings(host, port, database, username))
        {
            error = W("Messages.PgSettingsRequired", "PostgreSQL settings are incomplete.");
            return false;
        }

        var networkName = _licenseNetworkName.Text.Trim();
        var licenseNetworkPassword = _licenseNetworkPassword.Password;
        var licenseServerHost = string.Empty;
        var licenseServerPort = 443;
        var licenseServerUsername = _licenseServerUsername.Text.Trim();
        var licenseServerPassword = _licenseServerPassword.Password;

        if (SelectedLicenseLocation == LicenseLocation.LocalNetwork &&
            string.IsNullOrWhiteSpace(networkName))
        {
            error = W("Messages.LicenseNetworkNameRequired", "Enter the ShouTech license service name. This is not your Wi-Fi network name.");
            return false;
        }

        if (SelectedLicenseLocation == LicenseLocation.Server)
        {
            if (!TryParseLicenseServerAddress(_licenseServerAddress.Text, out licenseServerHost, out licenseServerPort))
            {
                error = W("Messages.LicenseServerAddressInvalid", "Enter a valid license server address and port.");
                return false;
            }

            if ((licenseServerUsername.Length == 0) != (licenseServerPassword.Length == 0))
            {
                error = W("Messages.LicenseServerCredentialsIncomplete", "Enter both the authentication user and password, or leave both empty.");
                return false;
            }
        }

        details = new PgServerDetails(
            host, port, database, username, _password.Password, SelectedLicenseLocation,
            networkName, licenseNetworkPassword, licenseServerHost, licenseServerPort,
            licenseServerUsername, licenseServerPassword);
        return true;
    }

    internal static string FormatLicenseServerAddress(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host))
            return string.Empty;

        var normalized = host.Trim();
        if (normalized.Contains(':') && !normalized.StartsWith("[", StringComparison.Ordinal))
            normalized = $"[{normalized}]";

        return $"{normalized}:{(port is >= 1 and <= 65535 ? port : 443)}";
    }

    internal static bool TryParseLicenseServerAddress(string value, out string host, out int port)
    {
        host = string.Empty;
        port = 443;
        var address = (value ?? string.Empty).Trim();
        if (address.Length == 0 || address.Any(char.IsWhiteSpace))
            return false;

        if (address.StartsWith("[", StringComparison.Ordinal))
        {
            var close = address.IndexOf(']');
            if (close <= 1)
                return false;

            host = address[1..close];
            if (close + 1 < address.Length)
            {
                if (address[close + 1] != ':' ||
                    !int.TryParse(address[(close + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out port))
                    return false;
            }
        }
        else
        {
            var firstColon = address.IndexOf(':');
            var lastColon = address.LastIndexOf(':');
            if (firstColon > 0 && firstColon == lastColon)
            {
                host = address[..lastColon];
                if (!int.TryParse(address[(lastColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port))
                    return false;
            }
            else
            {
                host = address;
            }
        }

        return !string.IsNullOrWhiteSpace(host) &&
               Uri.CheckHostName(host) != UriHostNameType.Unknown &&
               port is >= 1 and <= 65535;
    }

    internal static bool TryParseAddress(string value, out string host, out int port)
    {
        host = string.Empty;
        port = 5432;
        var address = (value ?? string.Empty).Trim();
        if (address.Length == 0 || address.Any(char.IsWhiteSpace))
            return false;

        if (address.StartsWith("[", StringComparison.Ordinal))
        {
            var close = address.IndexOf(']');
            if (close <= 1)
                return false;
            host = address[1..close];
            if (close + 1 < address.Length)
            {
                if (address[close + 1] != ':' ||
                    !int.TryParse(address[(close + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out port))
                    return false;
            }
        }
        else
        {
            var firstColon = address.IndexOf(':');
            var lastColon = address.LastIndexOf(':');
            if (firstColon == 0)
                return false;
            if (firstColon > 0 && firstColon == lastColon)
            {
                host = address[..lastColon];
                if (!int.TryParse(address[(lastColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port))
                    return false;
            }
            else
            {
                host = address;
            }
        }

        return !string.IsNullOrWhiteSpace(host) && port is >= 1 and <= 65535;
    }

    private static string FormatAddress(string host, int port)
    {
        var value = string.IsNullOrWhiteSpace(host) ? "localhost" : host.Trim();
        if (value.Contains(':') && !value.StartsWith("[", StringComparison.Ordinal))
            value = $"[{value}]";
        return $"{value}:{(port is >= 1 and <= 65535 ? port : 5432)}";
    }

    private string W(string key, string englishFallback)
        => AppServiceHost.Localization.GetString($"CompanyWizard.{key}", _languageCode, englishFallback);
}
