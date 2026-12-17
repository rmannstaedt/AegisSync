using AegisSync.Presentation.Wpf.Services;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies UI layout store behavior against its callers' expectations.
public sealed class UiLayoutStoreTests
{
    [Fact]
    public void ResetToDefaults_ReplacesAndPersistsBothPartsOfTheLayout()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "ui-layout.json");
        var store = new UiLayoutStore(path);
        store.Update(state =>
        {
            state.Window.Width = 1270;
            state.Window.IsMaximized = true;
            state.Jobs.JobsListWeight = 8;
            state.Jobs.LeftPanes = ["Runs", "NamedJobs"];
            state.Jobs.JobDefinitionColumns = ["Status", "Name"];
        });
        var before = store.Load();
        var notifications = 0;
        store.LayoutReset += (_, _) =>
        {
            notifications++;
            Assert.NotSame(before, store.Load());
            Assert.Null(store.Load().Jobs.LeftPanes);
        };

        Assert.True(store.ResetToDefaults());

        Assert.Equal(1, notifications);
        var persisted = new UiLayoutStore(path).Load();
        Assert.Null(persisted.Window.Width);
        Assert.False(persisted.Window.IsMaximized);
        Assert.Null(persisted.Jobs.JobsListWeight);
        Assert.Null(persisted.Jobs.LeftPanes);
        Assert.Null(persisted.Jobs.JobDefinitionColumns);
    }

    [Fact]
    public void Update_WhenLayoutPathCannotBeWritten_DoesNotThrowAndKeepsMemoryState()
    {
        using var temp = new TempDirectory();
        var unwritablePath = temp.PathFor("ui-layout.json");
        Directory.CreateDirectory(unwritablePath);
        var store = new UiLayoutStore(unwritablePath);

        store.Update(state => state.Window.Width = 1024);

        Assert.Equal(1024, store.Load().Window.Width);
    }

    [Fact]
    public void ResetToDefaults_WhenLayoutPathCannotBeWritten_StillResetsTheSession()
    {
        using var temp = new TempDirectory();
        var store = new UiLayoutStore(temp.PathFor("ui-layout.json"));
        store.Update(state => state.Window.Width = 1280);

        Assert.False(store.ResetToDefaults());
        Assert.Null(store.Load().Window.Width);
    }
}
