using System.IO;
using System.Text.Json;

namespace AegisSync.Presentation.Wpf.Services;

internal sealed class UiLayoutStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private UiLayoutState? _state;

    public static UiLayoutStore Shared { get; } = new();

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

    private void TrySave(UiLayoutState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(state, Options);
            File.WriteAllText(_path, json);
        }
        catch
        {
            // Layout persistence is a convenience; it must not crash the UI during close/unload.
        }
    }
}

internal sealed class UiLayoutState
{
    public WindowLayoutState Window { get; set; } = new();
    public JobsLayoutState Jobs { get; set; } = new();
}

internal sealed class WindowLayoutState
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool IsMaximized { get; set; }
}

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
