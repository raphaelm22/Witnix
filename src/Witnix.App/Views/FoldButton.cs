using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Witnix.App.Views;

/// A button that folds and unfolds what follows it, and tells a screen reader which it is now.
/// Who folds sets IsOpen; the click does the folding (Command).
public sealed class FoldButton : Button
{
    public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<FoldButton, bool>(nameof(IsOpen));

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    // it looks like any button
    protected override Type StyleKeyOverride => typeof(Button);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer : ButtonAutomationPeer, IExpandCollapseProvider
    {
        readonly FoldButton button;

        public Peer(FoldButton owner) : base(owner)
        {
            button = owner;
            owner.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsOpenProperty)
                    RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                        State((bool)e.OldValue!), State((bool)e.NewValue!));
            };
        }

        static ExpandCollapseState State(bool open) => open ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        public ExpandCollapseState ExpandCollapseState => State(button.IsOpen);
        public bool ShowsMenu => false;

        public void Expand()
        {
            if (!button.IsOpen) Toggle();
        }

        public void Collapse()
        {
            if (button.IsOpen) Toggle();
        }

        void Toggle() => button.Command?.Execute(button.CommandParameter);
    }
}
