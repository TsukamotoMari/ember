using System.IO;
using Ember.Core;

namespace Ember.Tests;

public class InstallInfoTests
{
    [Fact]
    public void Uninstall_entry_points_at_the_installed_exe()
    {
        var values = InstallInfo.UninstallValues(@"C:\Users\x\AppData\Local\Programs\Ember", "1.2.3", 5 * 1024 * 1024)
            .ToDictionary(v => v.Name, v => v.Value);

        Assert.Equal(@"""C:\Users\x\AppData\Local\Programs\Ember\Ember.exe"" --uninstall", values["UninstallString"]);
        Assert.Equal("1.2.3", values["DisplayVersion"]);
        Assert.Equal(5 * 1024, values["EstimatedSize"]); // KB, as a DWORD
        Assert.IsType<int>(values["NoModify"]);
    }

    [Fact]
    public void Only_the_real_install_folder_is_safe_to_delete()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Ember-install-test-" + Guid.NewGuid().ToString("N"), "Ember");
        var previous = Environment.GetEnvironmentVariable("EMBER_INSTALL_DIR");
        Environment.SetEnvironmentVariable("EMBER_INSTALL_DIR", dir);
        try
        {
            Directory.CreateDirectory(dir);
            Assert.False(InstallInfo.IsSafeToDelete(dir)); // no Ember.exe inside

            File.WriteAllText(Path.Combine(dir, "Ember.exe"), "");
            Assert.True(InstallInfo.IsSafeToDelete(dir));
            Assert.True(InstallInfo.IsSafeToDelete(dir + Path.DirectorySeparatorChar));
            Assert.False(InstallInfo.IsSafeToDelete(Path.GetDirectoryName(dir)!)); // the parent
            Assert.False(InstallInfo.IsSafeToDelete(@"C:\"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("EMBER_INSTALL_DIR", previous);
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }
}
