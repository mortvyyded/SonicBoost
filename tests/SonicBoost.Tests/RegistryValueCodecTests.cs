using Microsoft.Win32;
using SonicBoost.Core.Backup;
using Xunit;

namespace SonicBoost.Tests;

public class RegistryValueCodecTests
{
    [Theory]
    [InlineData(RegistryValueKind.DWord, 42, "42")]
    [InlineData(RegistryValueKind.QWord, 4294967297L, "4294967297")]
    [InlineData(RegistryValueKind.String, "Deny", "Deny")]
    [InlineData(RegistryValueKind.Binary, new byte[] { 1, 2, 255 }, "0102FF")]
    public void EncodeRoundTripsSupportedScalars(RegistryValueKind kind, object value, string expectedEncoded)
    {
        var encoded = RegistryValueCodec.Encode(value, kind);
        Assert.Equal(expectedEncoded, encoded);
        Assert.Equal(value, RegistryValueCodec.Decode(kind, encoded));
    }

    [Fact]
    public void EncodeRoundTripsMultiString()
    {
        var value = new[] { "alpha", "beta", "gamma" };
        var encoded = RegistryValueCodec.Encode(value, RegistryValueKind.MultiString);
        Assert.Equal(value, RegistryValueCodec.Decode(RegistryValueKind.MultiString, encoded));
    }

    [Fact]
    public void MatchesRequiresExistingValueWithSameEncodedContent()
    {
        var snapshot = new RegistryValueSnapshot(true, RegistryValueKind.DWord, 0);
        Assert.True(RegistryValueCodec.Matches(snapshot, RegistryValueKind.DWord, 0));
        Assert.False(RegistryValueCodec.Matches(snapshot, RegistryValueKind.DWord, 1));
        Assert.False(RegistryValueCodec.Matches(new RegistryValueSnapshot(false, RegistryValueKind.Unknown, null),
            RegistryValueKind.DWord, 0));
    }

    [Fact]
    public void UnsupportedRegistryTypeIsRejected()
    {
        Assert.Throws<NotSupportedException>(() => RegistryValueCodec.Encode("x", RegistryValueKind.None));
    }
}
