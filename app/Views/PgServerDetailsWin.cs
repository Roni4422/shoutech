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
    string LicenseServerPassword = "",
    string LicenseNetworkHost = "",
    int LicenseNetworkPort = 443,
    string LicenseNetworkAddress = "");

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
    private readonly RadioButton _licenseThisDevice = new();
    private readonly RadioButton _licenseLocalNetwork = new();
    private readonly RadioButton _licenseServer = new();
    private readonly TextBox _licenseNetworkName = new();
    private readonly TextBox _licenseNetworkHost = new();
    private readonly TextBox _licenseNetworkAddress = new();
    private readonly TextBox _licenseNetworkPort = new() { Text = "443" };
    private readonly PasswordBox _licenseNetworkPassword = new();
    private readonly TextBox _licenseServerAddress = new();
    private readonly TextBox _licenseServerUsername = new();
    private readonly PasswordBox _licenseServerPassword = new();
    private readonly StackPanel _licenseNetworkFields = new();
    private readonly Button _discoverLicenseNetwork = new();
    private readonly Button _verifyLicenseNetwork = new();
    private readonly Button _verifyLicenseServer = new();
    private readonly ComboBox _licenseNetworkServices = new();
    private LicenseNetworkEndpoint? _selectedDiscoveredLicenseService;
    private readonly StackPanel _licenseServerFields = new();
    private readonly bool _licenseOnly;
    private readonly PgServerDetails? _existingLicenseSettings;
    private readonly LicenseLocation _initialLicenseLocation;

    public PgServerDetails? Details { get; private set; }

    public PgServerDetailsWin(
        string languageCode,
        string host,
        int port,
        string database,
        string username,
        string password,
        LicenseLocation licenseLocation = LicenseLocation.ThisDevice,
        PgServerDetails? existingLicenseSettings = null,
        bool licenseOnly = false) : base(false)
    {
        _languageCode = string.IsNullOrWhiteSpace(languageCode) ? "en" : languageCode;
        _licenseOnly = licenseOnly;
        _existingLicenseSettings = existingLicenseSettings;
        _initialLicenseLocation = licenseLocation;
        Title = _licenseOnly
            ? W("Messages.LicenseSetupTitle", "License setup")
            : W("Messages.PgServerDetailsTitle", "PostgreSQL server details");
        Width = _licenseOnly ? 520 : 500;
        Height = _licenseOnly ? 560 : 460;
        MinWidth = 440;
        MinHeight = 360;
        ResizeMode = ResizeMode.CanResize;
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
            _licenseNetworkHost.Text = existingLicenseSettings.LicenseNetworkHost;
            _licenseNetworkAddress.Text = existingLicenseSettings.LicenseNetworkAddress;
            _licenseNetworkPort.Text = existingLicenseSettings.LicenseNetworkPort.ToString(CultureInfo.InvariantCulture);
            _licenseNetworkPassword.Password = existingLicenseSettings.LicenseNetworkPassword;
            if (!string.IsNullOrWhiteSpace(existingLicenseSettings.LicenseNetworkHost))
                _status.Text = $"{existingLicenseSettings.LicenseNetworkHost} ({existingLicenseSettings.LicenseNetworkAddress}:{existingLicenseSettings.LicenseNetworkPort})";
            _licenseServerAddress.Text = FormatLicenseServerAddress(
                existingLicenseSettings.LicenseServerHost,
                existingLicenseSettings.LicenseServerPort);
            _licenseServerUsername.Text = existingLicenseSettings.LicenseServerUsername;
            _licenseServerPassword.Password = existingLicenseSettings.LicenseServerPassword;
        }

        var root = new Grid { Margin = new Thickness(16) };
        for (var row = 0; row < 8; row++)
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        if (!_licenseOnly)
        {
            AddField(root, 0, W("Fields.lblPgHost", "Server address *"), _address,
                W("Messages.PgServerAddressHint", "Enter a host name or IP address. You may include :port; the default is 5432."));
            AddField(root, 1, W("Fields.lblPgDatabase", "Database name *"), _database, null);
            AddField(root, 2, W("Fields.lblPgPassword", "Password"), _password, null);
        }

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
        licensePanel.Visibility = _licenseOnly ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(licensePanel, _licenseOnly ? 0 : 3);
        root.Children.Add(licensePanel);

        _licenseNetworkFields.Margin = new Thickness(0, 2, 0, 8);
        var discoveryRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        _discoverLicenseNetwork.Content = W("Messages.LicenseDiscover", "Find license services");
        _discoverLicenseNetwork.MinHeight = 28;
        _discoverLicenseNetwork.Margin = new Thickness(0, 0, 8, 0);
        _discoverLicenseNetwork.Click += async (_, _) => await DiscoverLicenseServicesAsync();
        DockPanel.SetDock(_discoverLicenseNetwork, Dock.Left);
        discoveryRow.Children.Add(_discoverLicenseNetwork);
        _verifyLicenseNetwork.Content = W("Messages.LicenseVerifyTls", "Verify TLS");
        _verifyLicenseNetwork.MinHeight = 28;
        _verifyLicenseNetwork.Margin = new Thickness(0, 0, 8, 0);
        _verifyLicenseNetwork.Click += async (_, _) => await VerifyDiscoveredLicenseServiceAsync();
        DockPanel.SetDock(_verifyLicenseNetwork, Dock.Left);
        discoveryRow.Children.Add(_verifyLicenseNetwork);
        _licenseNetworkServices.MinHeight = 28;
        _licenseNetworkServices.SelectionChanged += (_, _) => SelectDiscoveredLicenseService();
        discoveryRow.Children.Add(_licenseNetworkServices);
        _licenseNetworkFields.Children.Add(discoveryRow);
        AddField(_licenseNetworkFields, 0,
            W("Messages.LicenseNetworkName", "License network / service name *"),
            _licenseNetworkName,
            W("Messages.LicenseNetworkNameHint", "The ShouTech license service name, not the Wi-Fi network name."));
        AddField(_licenseNetworkFields, 1,
            W("Messages.LicenseNetworkHost", "License service DNS name *"),
            _licenseNetworkHost,
            W("Messages.LicenseNetworkEndpointHint", "Enter the DNS name used to verify the server identity. If the address is blank, this name is also used to connect."));
        AddField(_licenseNetworkFields, 2,
            W("Messages.LicenseNetworkAddress", "License service address"),
            _licenseNetworkAddress,
            null);
        AddField(_licenseNetworkFields, 3,
            W("Messages.LicenseNetworkPort", "License service port"),
            _licenseNetworkPort,
            null);
        AddField(_licenseNetworkFields, 4,
            W("Messages.LicenseServicePassword", "License service password"),
            _licenseNetworkPassword,
            W("Messages.LicenseServicePasswordHint", "Use the credential issued for the ShouTech license service. Never enter a Wi-Fi password."));
        _licenseNetworkFields.Visibility = Visibility.Collapsed;
        Grid.SetRow(_licenseNetworkFields, _licenseOnly ? 1 : 4);
        root.Children.Add(_licenseNetworkFields);

        _licenseServerFields.Margin = new Thickness(0, 2, 0, 8);
        _verifyLicenseServer.Content = W("Messages.LicenseVerifyTls", "Verify TLS");
        _verifyLicenseServer.MinHeight = 28;
        _verifyLicenseServer.Margin = new Thickness(0, 0, 0, 8);
        _verifyLicenseServer.Click += async (_, _) => await VerifyConfiguredLicenseServerAsync();
        _licenseServerFields.Children.Add(_verifyLicenseServer);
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
        Grid.SetRow(_licenseServerFields, _licenseOnly ? 1 : 4);
        root.Children.Add(_licenseServerFields);
        UpdateLicenseFieldsVisibility();

        var advanced = new Expander
        {
            Header = W("Messages.PgAdvancedLogin", "Advanced login settings"),
            Margin = new Thickness(0, 4, 0, 4),
            IsExpanded = false,
            Visibility = _licenseOnly ? Visibility.Collapsed : Visibility.Visible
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
        Grid.SetRow(advanced, _licenseOnly ? 2 : 5);
        root.Children.Add(advanced);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 8, 0, 8);
        _status.Foreground = SystemColors.GrayTextBrush;
        Grid.SetRow(_status, _licenseOnly ? 3 : 6);
        root.Children.Add(_status);

        var buttons = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _test.Content = W("Buttons.TestConnection", "Test connection");
        _test.Visibility = _licenseOnly ? Visibility.Collapsed : Visibility.Visible;
        _test.MinWidth = 112;
        _test.Margin = new Thickness(4, 0, 4, 0);
        _test.Click += async (_, _) => await TestConnectionAsync();
        Grid.SetColumn(_test, 1);
        buttons.Children.Add(_test);

        _save.Content = _licenseOnly
            ? W("Buttons.SaveLicenseSettings", "Save license settings")
            : W("Buttons.Save", "Save");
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
        Grid.SetRow(buttons, _licenseOnly ? 4 : 7);
        root.Children.Add(buttons);

        Content = root;
        Loaded += (_, _) =>
        {
            if (_licenseOnly)
                _licenseThisDevice.Focus();
            else
                _address.Focus();
        };
    }

    private void ConfigureLicenseChoice(RadioButton control, string key, string fallback, LicenseLocation location)
    {
        control.GroupName = "LicenseLocation";
        control.Content = W(key, fallback);
        control.Margin = new Thickness(0, 0, 18, 4);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Checked += (_, _) => UpdateLicenseFieldsVisibility();
        control.Tag = location;
    }

    private LicenseLocation SelectedLicenseLocation =>
        _licenseLocalNetwork.IsChecked == true
            ? LicenseLocation.LocalNetwork
            : _licenseServer.IsChecked == true
                ? LicenseLocation.Server
                : LicenseLocation.ThisDevice;

    private async System.Threading.Tasks.Task DiscoverLicenseServicesAsync()
    {
        _discoverLicenseNetwork.IsEnabled = false;
        _licenseNetworkServices.IsEnabled = false;
        _licenseNetworkServices.Items.Clear();
        _selectedDiscoveredLicenseService = null;
        _status.Text = W("Messages.LicenseDiscovering", "Searching this local network for ShouTech license services...");

        try
        {
            var services = await LicenseNetworkDiscovery.DiscoverAsync();
            foreach (var service in services)
            {
                _licenseNetworkServices.Items.Add(new ComboBoxItem
                {
                    Content = $"{service.InstanceName} — {service.DisplayEndpoint}",
                    Tag = service
                });
            }

            if (_licenseNetworkServices.Items.Count == 0)
            {
                _status.Text = W("Messages.LicenseDiscoveryNone", "No ShouTech license service was discovered. Check that the license server is running and local network discovery is allowed.");
                return;
            }

            _licenseNetworkServices.SelectedIndex = 0;
            _status.Text = W("Messages.LicenseDiscoveryUnverified", "Service discovered. Its identity is not verified yet; no license is granted by discovery alone.");
        }
        catch (OperationCanceledException)
        {
            _status.Text = W("Messages.LicenseDiscoveryCancelled", "Network discovery was cancelled.");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PgServerDetailsWin.DiscoverLicenseServices");
            _status.Text = W("Messages.LicenseDiscoveryFailed", "Could not search the local network for license services.");
        }
        finally
        {
            _discoverLicenseNetwork.IsEnabled = true;
            _licenseNetworkServices.IsEnabled = true;
        }
    }

    private async System.Threading.Tasks.Task VerifyDiscoveredLicenseServiceAsync()
    {
        if (!TryParseLicenseNetworkEndpoint(
                _licenseNetworkHost.Text, _licenseNetworkAddress.Text, _licenseNetworkPort.Text,
                out var host, out var address, out var port))
        {
            _status.Text = W("Messages.LicenseNetworkEndpointInvalid", "Enter a valid DNS host, optional IP address, and port.");
            return;
        }

        _verifyLicenseNetwork.IsEnabled = false;
        _status.Text = W("Messages.LicenseTlsVerifying", "Verifying the server TLS certificate...");
        try
        {
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = await LicenseServerTransportProbe.VerifyTlsAsync(
                address, port, host, timeout.Token);
            _status.Text = W("Messages.LicenseTlsVerifiedNoLease", "TLS certificate verified. The license protocol is not enabled; no seat was acquired.")
                + $" ({result.Protocol}, SHA-256 {result.CertificateThumbprint})";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PgServerDetailsWin.VerifyLicenseNetworkEndpoint");
            _status.Text = W("Messages.LicenseTlsFailed", "TLS identity verification failed. No license was granted.");
        }
        finally
        {
            _verifyLicenseNetwork.IsEnabled = true;
        }
    }

    private async System.Threading.Tasks.Task VerifyConfiguredLicenseServerAsync()
    {
        if (!TryParseLicenseServerAddress(_licenseServerAddress.Text, out var host, out var port))
        {
            _status.Text = W("Messages.LicenseServerAddressInvalid", "Enter a valid license server address and port.");
            return;
        }

        _verifyLicenseServer.IsEnabled = false;
        _status.Text = W("Messages.LicenseTlsVerifying", "Verifying the server TLS certificate...");
        try
        {
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = await LicenseServerTransportProbe.VerifyTlsAsync(host, port, host, timeout.Token);
            _status.Text = W("Messages.LicenseTlsVerifiedNoLease", "TLS certificate verified. The license protocol is not enabled; no seat was acquired.")
                + $" ({result.Protocol}, SHA-256 {result.CertificateThumbprint})";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PgServerDetailsWin.VerifyConfiguredLicenseServer");
            _status.Text = W("Messages.LicenseTlsFailed", "TLS identity verification failed. No license was granted.");
        }
        finally
        {
            _verifyLicenseServer.IsEnabled = true;
        }
    }

    private void SelectDiscoveredLicenseService()
    {
        _selectedDiscoveredLicenseService =
            (_licenseNetworkServices.SelectedItem as ComboBoxItem)?.Tag as LicenseNetworkEndpoint;

        if (_selectedDiscoveredLicenseService is { } service)
        {
            _licenseNetworkName.Text = service.InstanceName;
            _licenseNetworkHost.Text = service.Hostname;
            _licenseNetworkAddress.Text = service.Address.ToString();
            _licenseNetworkPort.Text = service.Port.ToString(CultureInfo.InvariantCulture);
            _status.Text = W("Messages.LicenseDiscoveryUnverified", "Service discovered. Its identity is not verified yet; no license is granted by discovery alone.");
        }
    }

    private void UpdateLicenseFieldsVisibility()
    {
        _licenseNetworkFields.Visibility = _licenseOnly && SelectedLicenseLocation == LicenseLocation.LocalNetwork
            ? Visibility.Visible
            : Visibility.Collapsed;
        _licenseServerFields.Visibility = _licenseOnly && SelectedLicenseLocation == LicenseLocation.Server
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static void AddField(Panel root, int row, string label, Control field, string? hint)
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
        var host = string.Empty;
        var port = 5432;
        if (!_licenseOnly)
        {
            if (!TryParseAddress(_address.Text, out host, out port))
            {
                error = W("Messages.PgServerAddressInvalid", "Enter a valid server address and port.");
                return false;
            }
        }
        else if (_existingLicenseSettings is not null)
        {
            host = _existingLicenseSettings.Host;
            port = _existingLicenseSettings.Port;
        }

        var database = _database.Text.Trim();
        var username = _username.Text.Trim();
        if (!_licenseOnly && !PgConn.HasSettings(host, port, database, username))
        {
            error = W("Messages.PgSettingsRequired", "PostgreSQL settings are incomplete.");
            return false;
        }

        var licenseLocation = _licenseOnly
            ? SelectedLicenseLocation
            : _existingLicenseSettings?.LicenseLocation ?? _initialLicenseLocation;
        var networkName = _licenseOnly
            ? _licenseNetworkName.Text.Trim()
            : _existingLicenseSettings?.LicenseNetworkName ?? string.Empty;
        var networkHost = _licenseOnly
            ? _licenseNetworkHost.Text.Trim()
            : _existingLicenseSettings?.LicenseNetworkHost ?? string.Empty;
        var networkPort = _licenseOnly
            ? 443
            : _existingLicenseSettings?.LicenseNetworkPort ?? 443;
        var networkAddress = _licenseOnly
            ? _licenseNetworkAddress.Text.Trim()
            : _existingLicenseSettings?.LicenseNetworkAddress ?? string.Empty;
        var licenseNetworkPassword = _licenseOnly
            ? _licenseNetworkPassword.Password
            : _existingLicenseSettings?.LicenseNetworkPassword ?? string.Empty;
        var licenseServerHost = _licenseOnly ? string.Empty : _existingLicenseSettings?.LicenseServerHost ?? string.Empty;
        var licenseServerPort = _licenseOnly ? 443 : _existingLicenseSettings?.LicenseServerPort ?? 443;
        var licenseServerUsername = _licenseOnly
            ? _licenseServerUsername.Text.Trim()
            : _existingLicenseSettings?.LicenseServerUsername ?? string.Empty;
        var licenseServerPassword = _licenseOnly
            ? _licenseServerPassword.Password
            : _existingLicenseSettings?.LicenseServerPassword ?? string.Empty;

        if (_licenseOnly && licenseLocation == LicenseLocation.LocalNetwork)
        {
            if (string.IsNullOrWhiteSpace(networkName))
            {
                error = W("Messages.LicenseNetworkNameRequired", "Enter the ShouTech license service name. This is not your Wi-Fi network name.");
                return false;
            }

            if (!TryParseLicenseNetworkEndpoint(
                    _licenseNetworkHost.Text, _licenseNetworkAddress.Text, _licenseNetworkPort.Text,
                    out networkHost, out networkAddress, out networkPort))
            {
                error = W("Messages.LicenseNetworkEndpointInvalid", "Enter a valid DNS host, optional IP address, and port.");
                return false;
            }
        }

        if (_licenseOnly && licenseLocation == LicenseLocation.Server)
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
            host, port, database, username, _password.Password, licenseLocation,
            networkName, licenseNetworkPassword, licenseServerHost, licenseServerPort,
            licenseServerUsername, licenseServerPassword, networkHost, networkPort, networkAddress);
        return true;
    }

    internal static string FormatLicenseServerAddress(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host))
            return string.Empty;

        var normalized = host.Trim();
        if (normalized.Contains(':') && !normalized.StartsWith('['))
            normalized = $"[{normalized}]";

        return $"{normalized}:{(port is >= 1 and <= 65535 ? port : 443)}";
    }

    internal static bool TryParseLicenseNetworkEndpoint(
        string hostValue, string addressValue, string portValue,
        out string host, out string address, out int port)
    {
        host = NormalizeHost(hostValue);
        address = NormalizeHost(addressValue);
        port = 443;

        if (!string.IsNullOrWhiteSpace(portValue) &&
            !int.TryParse(portValue.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port))
            return false;

        if (port is < 1 or > 65535 || !IsValidHost(host))
            return false;

        if (address.Length == 0)
            address = host;

        return IsValidHost(address);
    }

    private static string NormalizeHost(string value)
    {
        var host = (value ?? string.Empty).Trim();
        return host.Length > 2 && host[0] == '[' && host[^1] == ']'
            ? host[1..^1]
            : host;
    }

    private static bool IsValidHost(string value)
        => !string.IsNullOrWhiteSpace(value)
           && !value.Any(char.IsWhiteSpace)
           && Uri.CheckHostName(value) != UriHostNameType.Unknown;

    internal static bool TryParseLicenseServerAddress(string value, out string host, out int port)
    {
        host = string.Empty;
        port = 443;
        var address = (value ?? string.Empty).Trim();
        if (address.Length == 0 || address.Any(char.IsWhiteSpace))
            return false;

        if (address.StartsWith('['))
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

        if (address.StartsWith('['))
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
        if (value.Contains(':') && !value.StartsWith('['))
            value = $"[{value}]";
        return $"{value}:{(port is >= 1 and <= 65535 ? port : 5432)}";
    }

    private string W(string key, string englishFallback)
        => AppServiceHost.Localization.GetString($"CompanyWizard.{key}", _languageCode, englishFallback);
}
