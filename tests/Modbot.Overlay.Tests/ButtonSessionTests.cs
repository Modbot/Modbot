using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests;

/// <summary>What the AI button shows of a listening session: the ear, or what it failed at.</summary>
public class ButtonSessionTests
{
    [Fact]
    public void ListeningPutsTheEarThereEvenWithoutDictate()
    {
        var card = ButtonScreen.Shown.WithSession(listening: true);

        Assert.Equal(DictateState.Ear, card.Dictate);
        Assert.Equal("Listening", card.DictateLabel);
    }

    [Fact]
    public void WithNothingToSayTheCardIsAsItWas()
        => Assert.Equal(ButtonScreen.Shown, ButtonScreen.Shown.WithSession(listening: false));

    [Fact]
    public void WhatFailedTakesTheLabel()
        => Assert.Equal("Could not listen.", ButtonScreen.Shown.WithSession(listening: false, "Could not listen.").DictateLabel);
}
