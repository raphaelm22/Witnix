using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Witnix.App.Views;

/// Soft shapes where a conversation's turns will be: the same columns and lines as theirs.
public sealed class TurnBones : StackPanel
{
    // how much of the reading column each line takes, turn by turn
    static readonly double[][] turns = [[0.94, 0.62], [0.88], [0.97, 0.91, 0.44], [0.72], [0.95, 0.58]];

    public TurnBones()
    {
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        IsHitTestVisible = false;
        foreach (var lines in turns)
        {
            var who = new Grid { Classes = { "turnwho" }, ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Top };
            who.Children.Add(Bone(24, 24, 12));
            var name = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0), Children = { Bone(72, 12), Bone(36, 10) } };
            Grid.SetColumn(name, 1);
            who.Children.Add(name);

            var said = new StackPanel { Spacing = 12, Margin = new Thickness(0, 6) };
            foreach (var part in lines)
                said.Children.Add(new Grid
                {
                    ColumnDefinitions = [new ColumnDefinition(part, GridUnitType.Star), new ColumnDefinition(1 - part, GridUnitType.Star)],
                    Children = { Bone(double.NaN, 12) },
                });
            Grid.SetColumn(said, 1);
            Children.Add(new Grid
            {
                Classes = { "turncols" }, Margin = new Thickness(0, 10),
                ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(1, GridUnitType.Star) { MaxWidth = 632 }],
                Children = { who, said },
            });
        }
    }

    static Border Bone(double width, double height, double radius = 6)
    {
        var bone = new Border { Classes = { "bone" }, Width = width, Height = height, CornerRadius = new CornerRadius(radius) };
        if (double.IsNaN(width)) bone.HorizontalAlignment = HorizontalAlignment.Stretch;
        return bone;
    }
}
