using System.Globalization;
using System.IO;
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
        if (dialog.ShowDialog() == true)
            RequestBox.Text = dialog.FileName;
    }

    private void BrowseOutput(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "License files (*.dat)|*.dat|All files (*.*)|*.*", FileName = "license.dat" };
        if (dialog.ShowDialog() == true)
            OutputBox.Text = dialog.FileName;
    }

    private string RunCli(string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        Console.SetOut(writer);
        Console.SetError(writer);
        try
        {
            Cli.Run(args);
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
        if (key.Length == 0 || company.Length == 0 || output.Length == 0)
        {
            StatusBox.Text = "ERROR: key file, company, and output file are required. Nothing issued.";
            return;
        }

        var bindingMode = (BindingBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Dongle";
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
            "issue", "--key", key, "--company", company,
            "--max-users", UsersBox.Text.Trim(),
            "--max-companies", CompaniesBox.Text.Trim(),
            "--expires", expires, "--out", output, "--force",
            "--binding-mode", (BindingBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Dongle"
        };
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
        StatusBox.Text = RunCli(args.ToArray());
    }

    private void VerifyLicense(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Text.Trim();
        var publicKey = key.Replace("-private.pem", "-public.pem", StringComparison.OrdinalIgnoreCase);
        StatusBox.Text = RunCli(new[] { "verify", "--pub", publicKey, "--file", OutputBox.Text.Trim() });
    }
}
