using System.Globalization;
using System.IO;
using Ember.Features;
using Ember.Features.Cleaner;

namespace Ember.Tests;

public class SizeTextTests
{
    [Theory]
    [InlineData(-5, "0 B")]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(3_565_158, "3.4 MB")]
    [InlineData(1_610_612_736, "1.5 GB")]
    public void Format_PicksAReadableUnit(long bytes, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, SizeText.Format(bytes));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ProfileUsage_AddsUpFilesAndIgnoresMissingFolders()
    {
        var root = Directory.CreateTempSubdirectory("ember-usage").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "deep"));
            File.WriteAllBytes(Path.Combine(root, "a", "one"), new byte[100]);
            File.WriteAllBytes(Path.Combine(root, "a", "deep", "two"), new byte[50]);
            Assert.Equal(150, ProfileUsage.Size([Path.Combine(root, "a"), Path.Combine(root, "missing")]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
