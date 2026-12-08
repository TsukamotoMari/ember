using System.IO;
using System.Runtime.CompilerServices;

namespace Ember.Tests;

internal static class TestSetup
{
    /// <summary>Points Ember's data folder at a throwaway directory before any Ember type loads.</summary>
    [ModuleInitializer]
    internal static void UseTempDataFolder()
    {
        var home = Path.Combine(Path.GetTempPath(), "Ember-tests-" + Environment.ProcessId);
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("EMBER_HOME", home);
    }
}
