using System.Windows;
using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AegisSync.Presentation.Wpf;

// Composes and starts the WPF control surface and manages its host lifetime.
public partial class App : System.Windows.Application
{
    private IServiceProvider? _services;

    public App()
    {
        WpfCrashLog.Register(this);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The URL selects the workstation's Windows control pipe.
        var orchestratorUrl = "http://127.0.0.1:9444";
        for (var i = 0; i < e.Args.Length - 1; i++)
        {
            if (string.Equals(e.Args[i], "--orchestrator-url", StringComparison.OrdinalIgnoreCase))
            {
                orchestratorUrl = e.Args[i + 1];
            }
        }

        orchestratorUrl = WindowsLocalControlChannel.LocalAddress(orchestratorUrl);
        var runtimeLog = new UiRuntimeLog();
        var services = new ServiceCollection();
        services.AddSingleton<IClock>(new SystemClock());
        services.AddSingleton(runtimeLog);
        services.AddSingleton<HttpOrchestratorControlClient>(_ =>
            new HttpOrchestratorControlClient(orchestratorUrl, runtimeLog.Write));
        services.AddSingleton<IOrchestratorControlClient>(sp => sp.GetRequiredService<HttpOrchestratorControlClient>());
        services.AddSingleton<IHealthClient>(sp => sp.GetRequiredService<IOrchestratorControlClient>());
        services.AddSingleton<IJobsClient>(sp => sp.GetRequiredService<IOrchestratorControlClient>());
        services.AddSingleton<IJobDetailsClient>(sp => sp.GetRequiredService<IOrchestratorControlClient>());
        services.AddSingleton<IReviewClient>(sp => sp.GetRequiredService<IOrchestratorControlClient>());
        services.AddSingleton<ITaskListClient>(sp => sp.GetRequiredService<IOrchestratorControlClient>());
        services.AddSingleton<IProfileClient>(sp => sp.GetRequiredService<IOrchestratorControlClient>());
        services.AddSingleton<IReportsClient>(sp => sp.GetRequiredService<IOrchestratorControlClient>());
        services.AddSingleton<ISettingsClient>(sp => sp.GetRequiredService<IOrchestratorControlClient>());
        services.AddSingleton(new UiRuntimeDetails(
            OrchestratorUrl: orchestratorUrl,
            LayoutFilePath: UiLayoutStore.DefaultPath,
            CrashLogFilePath: WpfCrashLog.DefaultPath,
            RuntimeLogFilePath: runtimeLog.FilePath,
            CommandLine: BuildCommandLine()));
        services.AddSingleton<IProfileRepository>(new JsonProfileRepository());
        services.AddSingleton<IFolderPicker, WpfFolderPicker>();
        services.AddSingleton<IFileOpener, WpfFileOpener>();

        services.AddSingleton<ServiceStatusViewModel>();
        services.AddSingleton<JobDetailsViewModel>();
        services.AddSingleton<NewJobWizardViewModel>();
        services.AddSingleton<WizardTasksViewModel>();
        services.AddSingleton<ProfilesViewModel>();
        services.AddTransient<ProfileEditorViewModel>();
        services.AddSingleton<ReportsListViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton(sp => new JobsListViewModel(
            sp.GetRequiredService<IJobsClient>(),
            sp.GetRequiredService<JobDetailsViewModel>(),
            sp.GetRequiredService<WizardTasksViewModel>(),
            sp.GetRequiredService<IFolderPicker>(),
            sp.GetRequiredService<IFileOpener>(),
            diagnosticsLog: runtimeLog.Write));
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
