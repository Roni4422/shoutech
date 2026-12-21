using System;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Vendor activation for the bundled PostgreSQL (owner rule
/// 2026-12-02): the bundled database password is set only by
/// ShouTech employees during installation/activation — a
/// customer-set database password is dangerous. This window is
/// reachable only through the vendor activation switch
/// (--vendor-activate-postgres, run by the installer or by an
/// employee); no customer-facing window opens it. The password is
/// stored only as the DPAPI-protected vendor blob and is never
/// shown again or logged.
/// </summary>
public sealed class VendorPgWin : BaseWin
{
    private readonly string _languageCode;
    private readonly PasswordBox _password = new();
    private readonly PasswordBox _confirm = new();
    private readonly TextBlock _status = new();

    public VendorPgWin(string languageCode) : base(false)
    {
        _languageCode = string.IsNullOrWhiteSpace(languageCode) ? "en" : languageCode;

        Title = W("Messages.VendorPgTitle", "Bundled PostgreSQL activation");
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        LangDirSv.ApplyToWindow(this, _languageCode);
        VisuId.ApplyWindow(this);

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var prompt = new TextBlock
        {
            Text = W("Messages.VendorPgPrompt",
                "ShouTech employees only: enter the bundled PostgreSQL password to activate it on this computer."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 2)
        };
        Grid.SetRow(prompt, 0);
        root.Children.Add(prompt);

        _password.Margin = new Thickness(0, 0, 0, 2);
        Grid.SetRow(_password, 1);
        root.Children.Add(_password);

        var confirmLabel = new TextBlock
        {
            Text = W("Messages.VendorPgConfirm", "Enter the password again to confirm."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 2)
        };
        Grid.SetRow(confirmLabel, 2);
        root.Children.Add(confirmLabel);

        _confirm.Margin = new Thickness(0, 0, 0, 2);
        Grid.SetRow(_confirm, 3);
        root.Children.Add(_confirm);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 0, 0, 2);
        Grid.SetRow(_status, 4);
        root.Children.Add(_status);

        var save = new Button
        {
            Content = W("Messages.VendorPgSave", "Set password"),
            MinWidth = 100,
            Margin = new Thickness(4, 0, 4, 0),
            IsDefault = true
        };
        save.Click += (_, _) => Save();
        var cancel = new Button
        {
            Content = W("Buttons.Cancel", "Cancel"),
            MinWidth = 88,
            Margin = new Thickness(4, 0, 4, 0),
            IsCancel = true
        };
        // End-side buttons through mirrored grid columns, so the
        // row mirrors with FlowDirection instead of pinning right.
        var buttons = new Grid();
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(save, 1);
        Grid.SetColumn(cancel, 2);
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 5);
        root.Children.Add(buttons);

        Content = root;
        Loaded += (_, _) => _password.Focus();
    }

    private void Save()
    {
        if (!string.Equals(_password.Password, _confirm.Password, StringComparison.Ordinal)
            || string.IsNullOrEmpty(_password.Password))
        {
            _status.Text = W("Messages.VendorPgMismatch", "The passwords do not match.");
            return;
        }

        try
        {
            PgBundle.SetVendorPassword(_password.Password);
            _status.Text = W("Messages.VendorPgSaved", "The bundled PostgreSQL password has been set.");
            DialogResult = true;
            Close();
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "VendorPgWin.Save");
            _status.Text = $"[{ex.Code}] " +
                AppHost.Errors.Resolve(ex.Code).Message;
        }
    }

    private string W(string key, string englishFallback)
        => AppServiceHost.Localization.GetString(
            $"CompanyWizard.{key}", _languageCode, englishFallback);
}
