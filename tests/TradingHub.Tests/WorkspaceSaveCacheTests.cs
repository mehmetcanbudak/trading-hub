using System.Runtime.CompilerServices;
using TradingHub.App.Services;

namespace TradingHub.Tests;

/// <summary>The workspace's skip of content it already committed this session.</summary>
public sealed class WorkspaceSaveCacheTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("th-save-cache-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Content_already_committed_is_not_rewritten_and_any_change_is()
    {
        string path = Path.Combine(_dir, "drawings.json");
        const string saved = "[{\"Kind\":\"HorizontalLine\",\"Price\":105}]";
        const string changed = "[{\"Kind\":\"HorizontalLine\",\"Price\":106}]"; // same length, one character differs
        Workspace.ReplaceIfChanged(path, saved);
        Assert.Equal(saved, File.ReadAllText(path));

        // the file changed behind the cache's back: saving the same content again does not touch it
        File.WriteAllText(path, "outside");
        Workspace.ReplaceIfChanged(path, saved);
        Assert.Equal("outside", File.ReadAllText(path));

        Workspace.ReplaceIfChanged(path, changed);
        Assert.Equal(changed, File.ReadAllText(path));
        File.Delete(path);
        Workspace.ReplaceIfChanged(path, changed); // a committed file that is gone is written again
        Assert.Equal(changed, File.ReadAllText(path));
    }

    [Fact]
    public void The_cache_does_not_keep_the_saved_text()
    {
        string path = Path.Combine(_dir, "workspace.json");
        var saved = Save(path, 'a');
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(saved.TryGetTarget(out _));

        // what it keeps still recognises that content
        File.WriteAllText(path, "outside");
        Save(path, 'a');
        Assert.Equal("outside", File.ReadAllText(path));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<string> Save(string path, char fill)
    {
        var text = new string(fill, 64 * 1024);
        Workspace.ReplaceIfChanged(path, text);
        return new WeakReference<string>(text);
    }
}
