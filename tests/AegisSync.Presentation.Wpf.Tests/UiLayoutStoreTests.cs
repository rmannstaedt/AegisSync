using AegisSync.Presentation.Wpf.Services;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies UI layout store behavior against its callers' expectations.
public sealed class UiLayoutStoreTests
{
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
}
