using NWOS.Core;
using Xunit;

namespace NWOS.DesktopShell.Tests;

public sealed class NwosVersionTests
{
    [Fact]
    public void Parses_and_formats_the_current_nwos_version()
    {
        var version = NwosVersion.Parse("VPT3 3.5.1.2");

        Assert.Equal(3, version.PrototypeNumber);
        Assert.Equal(3, version.UpdateNumber);
        Assert.Equal(5, version.UnderUpdateNumber);
        Assert.Equal(1, version.AdminNumber);
        Assert.Equal(2, version.BugFixNumber);
        Assert.Equal("VPT3 3.5.1.2", version.ToString());
    }

    [Theory]
    [InlineData("VPT3 3.5.2.0", -1)]
    [InlineData("VPT3 3.6.0.0", -1)]
    [InlineData("VPT4 0.0.0.0", -1)]
    [InlineData("VPT3 3.5.1.2", 0)]
    [InlineData("VPT3 3.5.1.1", 1)]
    [InlineData("VPT2 9.9.9.9", 1)]
    public void Compares_version_components_in_order(string otherText, int expectedSign)
    {
        var current = NwosVersion.Parse("VPT3 3.5.1.2");
        var other = NwosVersion.Parse(otherText);

        Assert.Equal(expectedSign, Math.Sign(current.CompareTo(other)));
        Assert.Equal(-expectedSign, Math.Sign(other.CompareTo(current)));
    }

    [Fact]
    public void Extracts_version_from_github_commit_message()
    {
        var version = NwosVersion.FindInText("NWOs VPT3 3.5.1.2\n\nRelease notes");

        Assert.NotNull(version);
        Assert.Equal("VPT3 3.5.1.2", version!.ToString());
    }

    [Fact]
    public void Rejects_invalid_version_text()
    {
        Assert.False(NwosVersion.TryParse("3.5.1.2", out _));
        Assert.False(NwosVersion.TryParse("VPT3 3.5.1", out _));
        Assert.Null(NwosVersion.FindInText("Keine Version vorhanden"));
    }
}
