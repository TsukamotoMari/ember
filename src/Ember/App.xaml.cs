using System.Windows;

namespace Ember;

public partial class App : Application
{
    /// <summary>URL passed on the command line (e.g. when Ember is the default browser).</summary>
    public static string? StartupUrl { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupUrl = e.Args.FirstOrDefault(a => !a.StartsWith('-'));
        base.OnStartup(e);
    }
}
