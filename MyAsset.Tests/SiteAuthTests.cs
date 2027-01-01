using MyAsset.Services.Auth;
using Xunit;

namespace MyAsset.Tests;

public class SiteAuthTests
{
    static readonly SiteAuthOptions On = new() { Password = "pw-example", ReadKey = "key-example" };

    [Fact]
    public void NoPassword_LoginIsOff()
        => Assert.True(SiteAuth.AllowsAnonymous(new SiteAuthOptions(), "Home", "Index", "GET", null));

    [Theory]
    [InlineData("Home", "Index", "GET", null, false)]
    [InlineData("Account", "Login", "POST", null, true)]
    [InlineData("TradeJournal", "Portfolio", "GET", "key-example", true)]
    [InlineData("TradeJournal", "Watchlist", "GET", "key-example", true)]
    [InlineData("TradeJournal", "Portfolio", "GET", "wrong", false)]
    [InlineData("TradeJournal", "Trades", "GET", "key-example", false)]
    [InlineData("TradeJournal", "Watchlist", "POST", "key-example", false)]
    public void Enabled_OnlyLoginAndReadKeyPagesAreOpen(string controller, string action, string method, string? key, bool expected)
        => Assert.Equal(expected, SiteAuth.AllowsAnonymous(On, controller, action, method, key));

    [Theory]
    [InlineData("pw-example", false, "example.com", true)]
    [InlineData("pw-example", true, "example.com", false)]
    [InlineData("pw-example", false, "localhost", false)]
    [InlineData("", false, "example.com", false)]
    public void NeedsHttps_OnlyWhenLoginIsOnOverPlainHttp(string password, bool isHttps, string host, bool expected)
        => Assert.Equal(expected, SiteAuth.NeedsHttps(new SiteAuthOptions { Password = password }, isHttps, host));

    [Fact]
    public void Throttle_LocksAfterFiveFails_ThenOpensAgain()
    {
        var t = new LoginThrottle();
        var now = new DateTime(2027, 1, 1);
        for (int i = 0; i < 4; i++) t.Fail("ip", now);
        Assert.False(t.IsLocked("ip", now));
        t.Fail("ip", now);
        Assert.True(t.IsLocked("ip", now));
        Assert.False(t.IsLocked("ip", now.AddMinutes(5)));
    }
}
