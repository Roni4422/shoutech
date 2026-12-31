using System.Globalization;
using System.IO;
using ShouTech.App.Services;
using System.Windows;
using Microsoft.Win32;

namespace LicenseCreator;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        UpdatePackageMode();
    }

    private void PackageChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => UpdatePackageMode();

    private void UpdatePackageMode()
    {
        if (PackageBox is null || ModulesBox is null)
            return;

        var package = (PackageBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString();
        ModulesBox.IsEnabled = string.Equals(package, "Custom modules", StringComparison.OrdinalIgnoreCase);
    }

    private void BrowseKey(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "PEM key files (*.pem)|*.pem|All files (*.*)|*.*" };
        if (dialog.ShowDialog() == true)
            KeyBox.Text = dialog.FileName;
    }

    private void BrowseRequest(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Activation requests (*.streq)|*.streq|All files (*.*)|*.*" };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var file = new FileInfo(dialog.FileName);
            if (!file.Exists || file.Length > 1_048_576)
                throw new InvalidOperationException("The activation request is missing or exceeds the 1 MB limit.");

            var request = ActivationCore.TryVerifyRequest(File.ReadAllText(dialog.FileName));
            if (request is null)
                throw new InvalidOperationException("The activation request signature or installation identity is invalid.");
            if (request.RequestedModules is null || request.RequestedModules.Count == 0)
                throw new InvalidOperationException("The verified activation request contains no module selection.");

            RequestBox.Text = dialog.FileName;
            ModulesBox.Text = string.Join(",", request.RequestedModules);
            if (request.RequestedMaxUsers.HasValue)
                UsersBox.Text = request.RequestedMaxUsers.Value.ToString(CultureInfo.InvariantCulture);
            if (request.RequestedMaxCompanies.HasValue)
                CompaniesBox.Text = request.RequestedMaxCompanies.Value.ToString(CultureInfo.InvariantCulture);
            var company = string.IsNullOrWhiteSpace(request.CompanyName)
                ? request.CompanyCode
                : request.CompanyName;
            if (!string.IsNullOrWhiteSpace(company))
                CompanyBox.Text = company;
            else
                CompanyBox.Clear();

            StatusBox.Text = "Request signature verified. The selected module scope is ready for issuance.";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            RequestBox.Text = string.Empty;
            StatusBox.Text = $"Request verification failed. Nothing issued. {ex.Message}";
        }
    }

    private void BrowseOutput(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "License files (*.dat)|*.dat|All files (*.*)|*.*", FileName = "license.dat" };
        if (dialog.ShowDialog() == true)
            OutputBox.Text = dialog.FileName;
    }

    private string RunCli(string[] args, string? password = null)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        Console.SetOut(writer);
        Console.SetError(writer);
        try
        {
            Cli.Run(args, password);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
        return writer.ToString().Trim();
    }

    private void CreateLicense(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Text.Trim();
        var company = CompanyBox.Text.Trim();
        var output = OutputBox.Text.Trim();
        var requestPath = RequestBox.Text.Trim();
        if (key.Length == 0 || output.Length == 0 || (company.Length == 0 && requestPath.Length == 0))
        {
            StatusBox.Text = "ERROR: key file, company or a verified activation request, and output file are required. Nothing issued.";
            return;
        }
        if (!ActivationCore.IsValidEmail(EmailBox.Text) || PasswordBox.Password.Length < 4)
        {
            StatusBox.Text = "ERROR: the user's email and small password (at least 4 characters) are required. Nothing issued.";
            return;
        }

        var bindingMode = (BindingBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Hardware";
        if (bindingMode.Equals("Dongle", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(DongleBox.Text))
        {
            StatusBox.Text = "Enter the serial number printed on the customer's dongle. Nothing issued.";
            return;
        }
        if (bindingMode.Equals("Hardware", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(RequestBox.Text))
        {
            StatusBox.Text = "Hardware binding requires a signed customer activation request containing the device fingerprint. Nothing issued.";
            return;
        }

        var expires = (ExpiresPicker.SelectedDate ?? new DateTime(2027, 12, 31))
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var args = new List<string>
        {
            "issue", "--key", key,
            "--max-users", UsersBox.Text.Trim(),
            "--max-companies", CompaniesBox.Text.Trim(),
            "--expires", expires, "--out", output, "--force",
            "--binding-mode", (BindingBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Hardware",
            "--email", EmailBox.Text.Trim()
        };
        if (company.Length > 0)
        {
            args.Add("--company");
            args.Add(company);
        }

        var selectedPackage = (PackageBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString();
        if (!string.IsNullOrWhiteSpace(selectedPackage) &&
            !string.Equals(selectedPackage, "Custom modules", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--package");
            args.Add(selectedPackage);
        }
        else
        {
            args.Add("--modules");
            args.Add(ModulesBox.Text.Trim());
        }

        if (string.Equals((BindingBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString(), "Dongle", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--dongle-serial");
            args.Add(DongleBox.Text.Trim());
        }
        if (RequestBox.Text.Trim().Length > 0)
        {
            args.Add("--request");
            args.Add(RequestBox.Text.Trim());
        }
        else
        {
            args.Add("--device-info");
            args.Add(DeviceBox.Text.Trim());
        }
        StatusBox.Text = RunCli(args.ToArray(), PasswordBox.Password);
        PasswordBox.Clear();
    }

    private void VerifyLicense(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Text.Trim();
        var publicKey = key.Replace("-private.pem", "-public.pem", StringComparison.OrdinalIgnoreCase);
        StatusBox.Text = RunCli(new[] { "verify", "--pub", publicKey, "--file", OutputBox.Text.Trim() });
    }
}
