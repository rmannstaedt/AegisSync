using System.IO;
using System.Reflection;
using System.Windows;

namespace AegisSync.Presentation.Wpf;

// Displays application identity and opens the embedded evaluation license for offline reading.
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();

        var assembly = typeof(AboutWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "0.0.0";
        VersionText.Text = $"Version {version}";
        CopyrightText.Text = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;

        using var license = assembly.GetManifestResourceStream("AegisSync.License")
            ?? throw new InvalidOperationException("The AegisSync license resource is missing.");
        using var reader = new StreamReader(license);
        LicenseText.Text = reader.ReadToEnd();
    }

    private void ViewLicense_Click(object sender, RoutedEventArgs e)
    {
        LicenseText.Visibility = Visibility.Visible;
        LicenseText.Focus();
    }
}
