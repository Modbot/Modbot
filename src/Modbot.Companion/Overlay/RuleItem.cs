namespace Modbot.Companion.Overlay;

/// <summary>One of the group's rules, as the Rules page lists and opens it.</summary>
/// <param name="Number">Its place in the list, from 1.</param>
/// <param name="Text">The whole text; some run to 1,500 letters.</param>
public sealed record RuleItem(Guid Id, int Number, string Title, string Text);
