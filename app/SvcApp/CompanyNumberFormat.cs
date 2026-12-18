using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ShouTech.App;

namespace ShouTech.App.Services;

/// <summary>
/// Formats monetary values with the active company's configured precision.
/// This is display-only: it never changes the stored decimal value.
/// </summary>
public static class CompanyNumberFormat
{
    public static int DecimalPlaces => Math.Clamp(AppState.CurrentDecimalPlaces, 0, 6);

    public static string FormatMoney(decimal value, CultureInfo? culture = null)
        => FormatMoney(value, DecimalPlaces, culture);

    public static string FormatMoney(decimal value, int decimalPlaces, CultureInfo? culture = null)
    {
        var precision = Math.Clamp(decimalPlaces, 0, 6);
        return value.ToString("N" + precision.ToString(CultureInfo.InvariantCulture),
            culture ?? CultureInfo.CurrentCulture);
    }

    public static string FormatMoney(decimal? value, CultureInfo? culture = null)
        => value.HasValue ? FormatMoney(value.Value, culture) : string.Empty;
}

/// <summary>
/// WPF binding converter for read-only monetary display cells.
/// Editing bindings remain decimal values and are not padded while typing.
/// </summary>
public sealed class CompanyMoneyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null)
            return string.Empty;

        try
        {
            var amount = value is decimal decimalValue
                ? decimalValue
                : System.Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            return CompanyNumberFormat.FormatMoney(amount, culture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return string.Empty;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = System.Convert.ToString(value, culture)?.Trim();
        if (string.IsNullOrEmpty(text))
            return null!;
        return decimal.TryParse(text, NumberStyles.Number, culture, out var amount)
            ? amount
            : DependencyProperty.UnsetValue;
    }
}
