using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace AegisSync.Presentation.Wpf.Converters;

// Fits folder summary text to the available display width.
public sealed class AdaptiveFolderSummaryTextConverter : IMultiValueConverter
{
    private const double MinimumGap = 18;
    private const string SegmentSeparator = " · ";

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var folderText = values.Length > 0 ? values[0] as string : null;
        var summaryText = values.Length > 1 ? values[1] as string : null;
        if (string.IsNullOrWhiteSpace(folderText) || string.IsNullOrWhiteSpace(summaryText))
            return "";

        if (values.Length < 3 ||
            values[2] is not double availableWidth ||
            double.IsNaN(availableWidth) ||
            availableWidth <= 0)
        {
            return "";
        }

        var textMeasurer = TextMeasurer.FromValues(values, culture);
        var summaryWidth = availableWidth - textMeasurer.Measure(folderText, FontWeights.SemiBold) - MinimumGap;
        if (summaryWidth <= 0)
            return "";

        if (textMeasurer.Measure(summaryText) <= summaryWidth)
            return summaryText;

        var segments = summaryText.Split(SegmentSeparator, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return "";

        var result = "";
        foreach (var segment in segments)
        {
            var candidate = string.IsNullOrEmpty(result) ? segment : result + SegmentSeparator + segment;
            if (textMeasurer.Measure(candidate) > summaryWidth)
                break;

            result = candidate;
        }

        return result;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        targetTypes.Select(_ => DependencyProperty.UnsetValue).ToArray();

    // Keeps text measurer information together while adaptive folder summary text converter processes it.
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
                values.ElementAtOrDefault(3) as FontFamily ?? new FontFamily("Segoe UI"),
                values.ElementAtOrDefault(4) is FontStyle style ? style : FontStyles.Normal,
                values.ElementAtOrDefault(5) is FontWeight weight ? weight : FontWeights.Normal,
                values.ElementAtOrDefault(6) is FontStretch stretch ? stretch : FontStretches.Normal,
                values.ElementAtOrDefault(7) is double fontSize && fontSize > 0 ? fontSize : 14);

        public double Measure(string text, FontWeight? fontWeight = null)
        {
            var formatted = new FormattedText(
                text,
                Culture,
                FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle, fontWeight ?? FontWeight, FontStretch),
                FontSize,
                Brushes.Black,
                1.0);

            return formatted.WidthIncludingTrailingWhitespace;
        }
    }
}
