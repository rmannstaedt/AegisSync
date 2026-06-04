using System.Windows;
using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AegisSync.Presentation.Wpf;

public partial class App : System.Windows.Application
{
    private IServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Composition root. The HTTP base address is configurable via --orchestrator-url
        // or the compatibility alias --master-url; default points at 127.0.0.1:9444.
        // ADR-014: loopback only.
        var orchestratorUrl = "http://127.0.0.1:9444";
        for (var i = 0; i < e.Args.Length - 1; i++)
        {
            if (string.Equals(e.Args[i], "--orchestrator-url", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.Args[i], "--master-url", StringComparison.OrdinalIgnoreCase))
            {
                orchestratorUrl = e.Args[i + 1];
            }
        }

        var services = new ServiceCollection();
        services.AddSingleton<IClock>(new SystemClock());
        services.AddSingleton<HttpOrchestratorControlClient>(_ => new HttpOrchestratorControlClient(orchestratorUrl));
        services.AddSingleton<IOrchestratorControlClient>(sp => sp.GetRequiredService<HttpOrchestratorControlClient>());
        services.AddSingleton<IMasterControlClient>(sp => sp.GetRequiredService<HttpOrchestratorControlClient>());
        services.AddSingleton(new UiRuntimeDetails(
            MasterUrl: orchestratorUrl,
            LayoutFilePath: UiLayoutStore.DefaultPath,
            CommandLine: BuildCommandLine()));
        services.AddSingleton<IProfileRepository>(new JsonProfileRepository());
        services.AddSingleton<IFolderPicker, WpfFolderPicker>();
        services.AddSingleton<IFileOpener, WpfFileOpener>();

        services.AddSingleton<ServiceStatusViewModel>();
        services.AddSingleton<JobsListViewModel>();
        services.AddSingleton<JobDetailsViewModel>();
        services.AddSingleton<NewJobWizardViewModel>();
        services.AddSingleton<WizardTasksViewModel>();
        services.AddSingleton<ProfilesViewModel>();
        services.AddSingleton<ProfileEditorViewModel>();
        services.AddSingleton<ReportsListViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<MainWindowViewModel>();

        _services = services.BuildServiceProvider();

        var window = new MainWindow
        {
            DataContext = _services.GetRequiredService<MainWindowViewModel>()
        };
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_services is IDisposable disposable) disposable.Dispose();
        base.OnExit(e);
    }

    private static string BuildCommandLine() =>
        string.Join(" ", Environment.GetCommandLineArgs().Select(FormatCommandLineArgument));

    private static string FormatCommandLineArgument(string value)
    {
        if (value.Length == 0)
            return "\"\"";

        var escaped = value.Replace("\"", "\\\"", StringComparison.Ordinal);
        return escaped.Any(char.IsWhiteSpace) ? $"\"{escaped}\"" : escaped;
    }
}
