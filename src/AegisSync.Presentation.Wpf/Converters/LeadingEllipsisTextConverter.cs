using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace AegisSync.Presentation.Wpf.Converters;

// Keeps the distinctive end of a path visible in a narrow cell.
public sealed class LeadingEllipsisTextConverter : IMultiValueConverter
{
    private const string Ellipsis = "...";

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var text = values.Length > 0 ? values[0] as string : null;
        if (string.IsNullOrWhiteSpace(text))
            return "";

        if (values.Length < 2 ||
            values[1] is not double availableWidth ||
            double.IsNaN(availableWidth) ||
            availableWidth <= 0)
        {
            return text;
        }

        var textMeasurer = TextMeasurer.FromValues(values, culture);
        if (textMeasurer.Measure(text) <= availableWidth)
            return text;

        var low = 1;
        var high = text.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            var candidate = Ellipsis + text[^mid..];
            if (textMeasurer.Measure(candidate) <= availableWidth)
                low = mid;
            else
                high = mid - 1;
        }

        return Ellipsis + text[^low..];
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        targetTypes.Select(_ => DependencyProperty.UnsetValue).ToArray();

    // Keeps text measurer information together while leading ellipsis text converter processes it.
    private sealed record TextMeasurer(
        CultureInfo Culture,
        FontFamily FontFamily,
        FontStyle FontStyle,
        FontWeight FontWeight,
        FontStretch FontStretch,
        double FontSize)
    {
        public static TextMeasurer FromValues(object[] values, CultureInfo culture) =>
            new(
                culture,
                values.ElementAtOrDefault(2) as FontFamily ?? new FontFamily("Segoe UI"),
                values.ElementAtOrDefault(3) is FontStyle style ? style : FontStyles.Normal,
                values.ElementAtOrDefault(4) is FontWeight weight ? weight : FontWeights.Normal,
                values.ElementAtOrDefault(5) is FontStretch stretch ? stretch : FontStretches.Normal,
                values.ElementAtOrDefault(6) is double fontSize && fontSize > 0 ? fontSize : 14);

        public double Measure(string text)
        {
            var formatted = new FormattedText(
                text,
                Culture,
                FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
                FontSize,
                Brushes.Black,
                1.0);

            return formatted.WidthIncludingTrailingWhitespace;
        }
    }
}
