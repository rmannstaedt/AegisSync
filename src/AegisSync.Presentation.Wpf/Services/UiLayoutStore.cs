using System.IO;
using System.Text.Json;

namespace AegisSync.Presentation.Wpf.Services;

// Persists window, splitter and pane layout across WPF sessions.
internal sealed class UiLayoutStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private UiLayoutState? _state;

    public static UiLayoutStore Shared { get; } = new();

    public event EventHandler? LayoutReset;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AegisSync",
        "ui-layout.json");

    public UiLayoutStore()
        : this(DefaultPath)
    {
    }

    internal UiLayoutStore(string path) => _path = path;

    public UiLayoutState Load()
    {
        lock (_gate)
        {
            if (_state is not null)
                return _state;

            try
            {
                if (File.Exists(_path))
                {
                    var json = File.ReadAllText(_path);
                    _state = JsonSerializer.Deserialize<UiLayoutState>(json, Options) ?? new UiLayoutState();
                }
                else
                {
                    _state = new UiLayoutState();
                }
            }
            catch
            {
                _state = new UiLayoutState();
            }

            return _state;
        }
    }

    public void Update(Action<UiLayoutState> update)
    {
        lock (_gate)
        {
            var state = Load();
            update(state);
            TrySave(state);
        }
    }

    public bool ResetToDefaults()
    {
        bool saved;
        lock (_gate)
        {
            _state = new UiLayoutState();
            saved = TrySave(_state);
        }

        LayoutReset?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    private bool TrySave(UiLayoutState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(state, Options);
            File.WriteAllText(_path, json);
            return true;
        }
        catch
        {
            // Layout persistence is a convenience; it must not crash the UI during close/unload.
            return false;
        }
    }
}

// Combines the shell and Jobs layout preferences persisted by the desktop.
internal sealed class UiLayoutState
{
    public WindowLayoutState Window { get; set; } = new();
    public JobsLayoutState Jobs { get; set; } = new();
}

// Stores window geometry and maximized state so the shell can restore placement.
internal sealed class WindowLayoutState
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool IsMaximized { get; set; }
}

// Stores Jobs pane, splitter and column placement across WPF sessions.
internal sealed class JobsLayoutState
{
    public double? JobsListWeight { get; set; }
    public double? DetailsWeight { get; set; }
    public double? RunningWeight { get; set; }
    public double? RecentWeight { get; set; }
    public List<string>? LeftPanes { get; set; }
    public List<string>? RightPanes { get; set; }
    public List<string>? JobDefinitionColumns { get; set; }
}
