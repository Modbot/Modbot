using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Modbot.Companion.App.Tests;

/// <summary>A button that cannot be pressed is drawn faint, in its own colours.</summary>
/// <remarks>
/// The theme's disabled button is a pale slab, which drew brighter than the live buttons beside it.
/// </remarks>
public sealed class DisabledButtonTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ADisabledButtonKeepsItsColoursAndIsDrawnFaint(bool primary, bool danger)
    {
        AvaloniaTestHost.Run(() =>
        {
            var button = Ui.Button("Test", primary, danger);
            var window = new Window { Content = button };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var drawn = button.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_ContentPresenter");

            Assert.Equal(1, button.Opacity);

            button.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Ui.DisabledOpacity, button.Opacity);
            Assert.Same(button.Background, drawn.Background);
            Assert.Same(button.BorderBrush, drawn.BorderBrush);

            button.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, button.Opacity);
            window.Close();
        });
    }
}
