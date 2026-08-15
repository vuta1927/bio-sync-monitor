using System.Text;
using BioQueueMonitor.Web.Auth;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class BasicAuthHeaderParserTests
{
    [Fact]
    public void TryParseDecodesValidBasicHeader()
    {
        var header = Encode("admin", "secret");

        var parsed = BasicAuthHeaderParser.TryParse(header, out var username, out var password);

        Assert.True(parsed);
        Assert.Equal("admin", username);
        Assert.Equal("secret", password);
    }

    [Fact]
    public void TryParsePreservesColonsInsidePassword()
    {
        var header = Encode("admin", "sec:ret:value");

        var parsed = BasicAuthHeaderParser.TryParse(header, out var username, out var password);

        Assert.True(parsed);
        Assert.Equal("admin", username);
        Assert.Equal("sec:ret:value", password);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bearer dG9rZW4=")]
    [InlineData("Basic not-base64!!!")]
    public void TryParseRejectsMissingOrMalformedHeaders(string? header)
    {
        var parsed = BasicAuthHeaderParser.TryParse(header, out var username, out var password);

        Assert.False(parsed);
        Assert.Equal(string.Empty, username);
        Assert.Equal(string.Empty, password);
    }

    [Fact]
    public void TryParseRejectsBase64WithoutColonSeparator()
    {
        var header = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("no-separator"));

        var parsed = BasicAuthHeaderParser.TryParse(header, out _, out _);

        Assert.False(parsed);
    }

    private static string Encode(string username, string password) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
}
