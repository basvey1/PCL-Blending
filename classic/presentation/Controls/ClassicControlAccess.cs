// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;

namespace PCLLF.Presentation.Controls;

/// <summary>The automation role a classic control exposes.</summary>
/// <summary>Shared shape tokens for the refreshed classic controls (mirrored by Application.xaml).</summary>
public static class ClassicTheme {
    /// <summary>Buttons, fields, drop-downs and menus.</summary>
    public const double ControlRadius = 6;
    /// <summary>Check boxes.</summary>
    public const double CheckRadius = 4;
    /// <summary>Cards and in-window dialogs.</summary>
    public const double CardRadius = 8;
}

/// <remarks><see cref="ListItem"/> is invoked; <see cref="SelectableListItem"/> keeps a single selection.</remarks>
public enum ClassicControlRole { Button, CheckBox, RadioButton, ListItem, SelectableListItem, Plain }

/// <summary>
/// Keyboard activation, keyboard-only focus rings and UI Automation for the classic LF controls.
/// The controls keep their pointer pipelines; keyboard and automation reuse the same semantic
/// activation (PerformClick / SetChecked) instead of synthesizing mouse input.
/// </summary>
public static class ClassicControlAccess {
    private static readonly ConcurrentDictionary<double, Style> FocusStyles = new();

    /// <summary>A rounded focus ring that WPF only shows after keyboard navigation.</summary>
    public static Style FocusRing(double radius) => FocusStyles.GetOrAdd(radius, static value => {
        var ring = new FrameworkElementFactory(typeof(Border));
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(value + 2));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        ring.SetValue(FrameworkElement.MarginProperty, new Thickness(-3));
        ring.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        ring.SetResourceReference(Border.BorderBrushProperty, "ColorBrush3");
        var style = new Style(typeof(Control));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = ring }));
        style.Seal();
        return style;
    });

    /// <summary>
    /// True when a modal layer (such as an open message box) covers <paramref name="element"/>; the window then keeps
    /// its own Enter/Escape handling. Set by the classic frontend.
    /// </summary>
    public static Func<FrameworkElement, bool>? IsInputBlocked { get; set; }

    /// <summary>
    /// Makes <paramref name="element"/> a keyboard tab stop whose Enter/Space runs <paramref name="activate"/>.
    /// Activation only follows keyboard focus: several LF controls take focus on mouse-down, and the window
    /// binds Enter to launching the game and confirming dialogs, which a clicked control must not swallow.
    /// </summary>
    public static void Attach(FrameworkElement element, Action activate, double radius) {
        element.Focusable = true;
        KeyboardNavigation.SetIsTabStop(element, true);
        element.FocusVisualStyle = FocusRing(radius);
        bool viaKeyboard = false;
        element.GotKeyboardFocus += (_, args) =>
            viaKeyboard = ReferenceEquals(args.NewFocus, element) && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        element.LostKeyboardFocus += (_, _) => viaKeyboard = false;
        element.PreviewMouseDown += (_, _) => viaKeyboard = false;
        element.KeyDown += (_, args) => {
            if (args.Handled || !viaKeyboard || !element.IsEnabled || !element.IsKeyboardFocused) return;
            if (args.Key is not (Key.Enter or Key.Space) || Keyboard.Modifiers != ModifierKeys.None) return;
            if (IsInputBlocked?.Invoke(element) == true) return;
            args.Handled = true;
            activate();
        };
    }

    /// <summary>Reports a changed toggle or selection state to UI Automation clients that are listening.</summary>
    public static void NotifyChecked(UIElement element, bool oldValue, bool newValue) {
        if (oldValue == newValue || !AutomationPeer.ListenerExists(AutomationEvents.PropertyChanged)) return;
        if (UIElementAutomationPeer.FromElement(element) is not ClassicControlPeer peer) return;
        if (peer.Role == ClassicControlRole.CheckBox)
            peer.RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty,
                oldValue ? ToggleState.On : ToggleState.Off, newValue ? ToggleState.On : ToggleState.Off);
        else if (peer.Role is ClassicControlRole.RadioButton or ClassicControlRole.SelectableListItem)
            peer.RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, oldValue, newValue);
    }
}

/// <summary>One automation peer for the classic controls; the role picks the exposed pattern.</summary>
public sealed class ClassicControlPeer : FrameworkElementAutomationPeer, IInvokeProvider, IToggleProvider, ISelectionItemProvider {
    private readonly Func<ClassicControlRole> _role;
    private readonly Func<string?> _name;
    private readonly Action _activate;
    private readonly Func<bool> _isChecked;

    public ClassicControlPeer(FrameworkElement owner, Func<ClassicControlRole> role, Func<string?> name, Action activate,
        Func<bool>? isChecked = null) : base(owner) {
        _role = role;
        _name = name;
        _activate = activate;
        _isChecked = isChecked ?? (() => false);
    }

    internal ClassicControlRole Role => _role();

    protected override string GetClassNameCore() => Owner.GetType().Name;

    protected override AutomationControlType GetAutomationControlTypeCore() => Role switch {
        ClassicControlRole.Button => AutomationControlType.Button,
        ClassicControlRole.CheckBox => AutomationControlType.CheckBox,
        ClassicControlRole.RadioButton => AutomationControlType.RadioButton,
        ClassicControlRole.ListItem or ClassicControlRole.SelectableListItem => AutomationControlType.ListItem,
        _ => AutomationControlType.Custom
    };

    protected override string GetNameCore() {
        string name = base.GetNameCore();
        if (!string.IsNullOrWhiteSpace(name)) return name;
        name = _name() ?? "";
        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        return Owner is FrameworkElement { ToolTip: string tip } ? tip : "";
    }

    protected override bool IsControlElementCore() => Owner.IsVisible;
    protected override bool IsKeyboardFocusableCore() => Owner.Focusable && Owner.IsEnabled;

    public override object? GetPattern(PatternInterface patternInterface) => (Role, patternInterface) switch {
        (ClassicControlRole.Button or ClassicControlRole.ListItem, PatternInterface.Invoke) => this,
        (ClassicControlRole.CheckBox, PatternInterface.Toggle) => this,
        (ClassicControlRole.RadioButton or ClassicControlRole.SelectableListItem, PatternInterface.SelectionItem) => this,
        _ => base.GetPattern(patternInterface)
    };

    private void Run() {
        if (!IsEnabled()) throw new ElementNotEnabledException();
        _activate();
    }

    void IInvokeProvider.Invoke() => Run();

    ToggleState IToggleProvider.ToggleState => _isChecked() ? ToggleState.On : ToggleState.Off;
    void IToggleProvider.Toggle() => Run();

    bool ISelectionItemProvider.IsSelected => _isChecked();
    IRawElementProviderSimple? ISelectionItemProvider.SelectionContainer => null;
    void ISelectionItemProvider.Select() { if (!_isChecked()) Run(); }
    void ISelectionItemProvider.AddToSelection() { if (!_isChecked()) Run(); }
    void ISelectionItemProvider.RemoveFromSelection() {
        // Radio rows keep exactly one selection; choosing another row is the only way to clear it.
        if (_isChecked()) throw new InvalidOperationException("单选项不能直接取消选择。");
    }
}
