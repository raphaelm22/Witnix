using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Witnix.App.Theming;

/// The styles of Motion.axaml. A class, as a StyleInclude made in code fails under NativeAOT.
public sealed partial class MotionStyles : Styles
{
    public MotionStyles() => AvaloniaXamlLoader.Load(this);
}
