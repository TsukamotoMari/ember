using Ember.Services;
using Microsoft.Win32;

namespace Ember.Tests;

/// <summary>
/// Writes to the real HKCU, so it only runs when EMBER_REGISTRY_TESTS=1 and Ember isn't already registered.
/// It always unregisters afterwards.
/// </summary>
public class DefaultBrowserTests
{
    [Fact]
    public void Register_then_Unregister_round_trips_cleanly()
    {
        if (Environment.GetEnvironmentVariable("EMBER_REGISTRY_TESTS") != "1") return;
        Assert.False(DefaultBrowser.IsRegistered, "Ember is already registered on this machine; refusing to touch it.");

        try
        {
            DefaultBrowser.Register();
            Assert.True(DefaultBrowser.IsRegistered);

            using var command = Registry.CurrentUser.OpenSubKey(@"Software\Classes\EmberHTML\shell\open\command");
            Assert.Equal($"\"{Environment.ProcessPath}\" \"%1\"", command?.GetValue("") as string);

            using var urls = Registry.CurrentUser.OpenSubKey(@"Software\Clients\StartMenuInternet\Ember\Capabilities\URLAssociations");
            Assert.Equal("EmberHTML", urls?.GetValue("https") as string);

            DefaultBrowser.RefreshRegistrationIfMoved(); // same path: must be a no-op, not throw
        }
        finally
        {
            DefaultBrowser.Unregister();
        }

        Assert.False(DefaultBrowser.IsRegistered);
        Assert.Null(Registry.CurrentUser.OpenSubKey(@"Software\Classes\EmberHTML"));
        Assert.Null(Registry.CurrentUser.OpenSubKey(@"Software\Clients\StartMenuInternet\Ember"));
    }
}
