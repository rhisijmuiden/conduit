using Conduit.Core.Storage;

namespace Conduit.Core.Tests;

public class PasswordPolicyTests
{
    [Theory]
    [InlineData("Password123")]
    [InlineData("P@ssw0rd2026!")]
    [InlineData("Welkom2026!")]
    [InlineData("123Welkom123")]
    [InlineData("Wachtwoord")]
    [InlineData("1234567890")]
    [InlineData("0987654321")]
    [InlineData("abcdefghijkl")]
    [InlineData("aaaaaaaaaaaa")]
    [InlineData("abababababab")]
    [InlineData("qwertyuiop")]
    public void Well_known_passwords_are_refused(string password) => Assert.True(PasswordPolicy.IsTooCommon(password));

    [Theory]
    [InlineData("correct horse battery staple")]
    [InlineData("kP9#vLq2xT")]
    [InlineData("welkom bij de fietsenmaker")]
    [InlineData("8261749305")]
    [InlineData("mijnwachtwoordisgeheim")]
    public void Other_passwords_are_accepted(string password) => Assert.False(PasswordPolicy.IsTooCommon(password));
}
