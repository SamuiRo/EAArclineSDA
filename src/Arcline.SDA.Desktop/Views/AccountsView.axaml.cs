using Arcline.SDA.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Arcline.SDA.Desktop.Views;

/// <summary>
/// Accounts screen. Accounts can be reordered by dragging them in the list: press, move past a small threshold,
/// release over another account. It uses plain pointer events and a hit test, so it behaves the same on every OS.
/// </summary>
public sealed partial class AccountsView : UserControl
{
    private const double DragThreshold = 6;
    private AccountItem? _pressed;
    private Point _pressedAt;
    private bool _dragging;

    public AccountsView()
    {
        InitializeComponent();
        // Tunnel so the ListBox's own selection handling still runs.
        AccountList.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        AccountList.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        AccountList.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        AccountList.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Tunnel);
    }

    private AccountItem? ItemAt(Point pointInList) =>
        (AccountList.InputHitTest(pointInList) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as AccountItem;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(AccountList).Properties.IsLeftButtonPressed) return;
        _pressedAt = e.GetPosition(AccountList);
        _pressed = ItemAt(_pressedAt);
        _dragging = false;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is null || !e.GetCurrentPoint(AccountList).Properties.IsLeftButtonPressed) return;
        var delta = e.GetPosition(AccountList) - _pressedAt;
        if (!_dragging && (Math.Abs(delta.X) > DragThreshold || Math.Abs(delta.Y) > DragThreshold))
        {
            _dragging = true;
            AccountList.Cursor = new Cursor(StandardCursorType.DragMove);
        }
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        var dragged = _pressed;
        var wasDragging = _dragging;
        EndDrag();
        if (!wasDragging || dragged is null || DataContext is not AccountsViewModel vm) return;

        var target = ItemAt(e.GetPosition(AccountList));
        if (target is null)
            vm.MoveAccount(dragged, vm.Accounts.Count - 1); // dropped below the last account
        else if (!ReferenceEquals(target, dragged))
            vm.MoveAccount(dragged, target);
        vm.Selected = dragged;
        e.Handled = true;
    }

    private void EndDrag()
    {
        _pressed = null;
        _dragging = false;
        AccountList.Cursor = Cursor.Default;
    }
}
