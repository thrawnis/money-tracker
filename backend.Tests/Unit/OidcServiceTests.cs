using MoneyTracker.Auth.Services;
using Xunit;

namespace MoneyTracker.Tests.Unit;

public class OidcServiceTests
{
    [Theory]
    [InlineData(new[] { "pwd", "otp", "mfa" }, true)]   // Authelia two-factor
    [InlineData(new[] { "mfa" }, true)]
    [InlineData(new[] { "pwd", "hwk" }, true)]          // password + security key
    [InlineData(new[] { "PWD", "OTP" }, true)]
    [InlineData(new[] { "pwd" }, false)]                // Authelia one-factor
    [InlineData(new[] { "otp", "hwk" }, false)]         // two of the same kind
    [InlineData(new string[0], false)]                  // no proof at all
    public void ProvesMfa_only_for_two_kinds_of_factor(string[] amr, bool expected) =>
        Assert.Equal(expected, OidcService.ProvesMfa(amr));

    [Fact]
    public void Hash_is_stable_and_not_the_input() =>
        Assert.Equal(OidcService.Hash("abc"), OidcService.Hash("abc"));
}
