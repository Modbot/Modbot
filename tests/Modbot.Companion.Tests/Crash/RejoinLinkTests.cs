using Modbot.Companion.Crash;
using Modbot.Companion.Instances;

namespace Modbot.Companion.Tests.Crash;

/// <summary>
/// The <c>vrchat://</c> address that starts VRChat straight back into a group instance.
/// </summary>
public class RejoinLinkTests
{
    private static InstanceLocation Instance(string raw)
    {
        Assert.True(InstanceLocation.TryParse(raw, out var location));
        return location;
    }

    [Fact]
    public void TheWorldTheInstanceAndTheQualifiersAreTheWholeAddress()
    {
        var link = RejoinLink.For(Instance("wrld_cat:98874~group(grp_cats)~groupAccessType(public)~region(use)"));

        Assert.Equal(
            "vrchat://launch?ref=vrchat.com&id=wrld_cat:98874~group(grp_cats)~groupAccessType(public)~region(use)",
            link.OriginalString);
    }

    [Fact]
    public void TheInstanceSecretIsNotInIt()
    {
        var link = RejoinLink.For(Instance("wrld_cat:98874~group(grp_cats)~nonce(secret)"));

        Assert.DoesNotContain("nonce", link.OriginalString, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", link.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatCouldEndTheIdEarlyIsEncodedAndTheRestIsLeftAlone()
    {
        // The instance id is text somebody typed. An ampersand or a hash would end the id, a
        // space would break the address, and a letter outside ASCII has to go as its UTF-8 bytes.
        var link = RejoinLink.For(Instance("wrld_cat:a&b #c é~group(grp_cats)"));

        Assert.Equal(
            "vrchat://launch?ref=vrchat.com&id=wrld_cat:a%26b%20%23c%20%C3%A9~group(grp_cats)",
            link.OriginalString);
    }
}
