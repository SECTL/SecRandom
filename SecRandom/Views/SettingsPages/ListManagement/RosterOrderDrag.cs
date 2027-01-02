using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SecRandom.Core.Controls;
using SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer;

namespace SecRandom.Views.SettingsPages.ListManagement;

// 表格滚动时会回收行和手柄。由表格捕获指针，始终保留按下时的条目。
internal sealed class RosterOrderDrag(DataGrid grid, Action<object, int> move)
{
    private readonly string _hint = RosterTransferText.Get("C_DragPosition");
    private readonly Border _marker = new() { Height = 3, IsHitTestVisible = false };
    private IPointer? _pointer;
    private DataGridRowsPresenter? _rows;
    private object? _entry;
    private int _startIndex;
    private double _startY, _y;
    private DispatcherTimer? _timer;

    internal Control CreateHandle()
    {
        var handle = new TouchDragThumb
        {
            Width = 34, Height = 36, Cursor = new Cursor(StandardCursorType.SizeNorthSouth),
            Classes = { "roster" }, IsEnabled = SettingsView.Current?.IsPreviewMode != true
        };
        AutomationProperties.SetName(handle, _hint);
        ToolTip.SetTip(handle, _hint);
        handle.AddHandler(InputElement.PointerPressedEvent, Press, RoutingStrategies.Tunnel);
        return handle;
    }

    private void Press(object? sender, PointerPressedEventArgs e)
    {
        if (_pointer is not null || !e.Pointer.IsPrimary || sender is not Control { DataContext: { } entry } handle ||
            e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed ||
            handle.FindAncestorOfType<DataGridRow>() is not { } row ||
            row.FindAncestorOfType<DataGridRowsPresenter>() is not { } rows ||
            grid.CollectionView is not DataGridCollectionView { Count: > 1 } || !grid.CommitEdit()) return;

        _entry = entry;
        _rows = rows;
        _startIndex = row.Index;
        _startY = _y = e.GetPosition(rows).Y;
        _pointer = e.Pointer;
        e.PreventGestureRecognition();
        e.Handled = true;
        grid.AddHandler(InputElement.PointerMovedEvent, Drag, RoutingStrategies.Tunnel);
        grid.AddHandler(InputElement.PointerReleasedEvent, Release, RoutingStrategies.Tunnel);
        grid.PointerCaptureLost += LostCapture;
        grid.Focus();
        grid.AddHandler(InputElement.KeyDownEvent, KeyDown, RoutingStrategies.Tunnel);
        _pointer.Capture(grid);
    }

    private void Drag(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _pointer || _rows is null) return;
        e.Handled = true;
        _y = e.GetPosition(_rows).Y;
        if (_timer is null)
        {
            if (Math.Abs(_y - _startY) < 5) return;
            _marker.Background = grid.TryFindResource("AccentFillColorDefaultBrush", out var brush) && brush is IBrush accent
                ? accent : Brushes.DodgerBlue;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Input, ScrollAtEdge);
            _timer.Start();
        }
        Preview();
    }

    private DataGridRow? RowAt(double y)
    {
        if (_rows is null) return null;
        var height = _rows.Bounds.Height;
        return _rows.GetVisualChildren().OfType<DataGridRow>()
            .Where(row => row.IsVisible && row.Bounds.Bottom > 0 && row.Bounds.Top < height && row.Index >= 0)
            .MinBy(row => Math.Max(row.Bounds.Top - y, y - row.Bounds.Bottom));
    }

    private void Preview()
    {
        var row = RowAt(_y);
        if (row is null || row.Index == _startIndex)
        {
            _marker.IsVisible = false;
            return;
        }
        _marker.IsVisible = true;
        if (_marker.Parent is null && AdornerLayer.GetAdornerLayer(grid) is { } layer)
            layer.Children.Add(_marker);
        _marker.VerticalAlignment = row.Index < _startIndex ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        AdornerLayer.SetAdornedElement(_marker, row);
    }

    private void ScrollAtEdge(object? sender, EventArgs e)
    {
        if (_rows is null || grid.CollectionView is not DataGridCollectionView { Count: > 1 } view) return;
        var bottom = _rows.Bounds.Height;
        var direction = _y < 24 ? -1 : _y > bottom - 24 ? 1 : 0;
        if (direction == 0 || RowAt(direction < 0 ? 0 : bottom) is not { } edge) return;
        var next = Math.Clamp(edge.Index + direction, 0, view.Count - 1);
        grid.ScrollIntoView(view.GetItemAt(next), null);
        Preview();
    }

    private void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _pointer || _rows is null) return;
        e.Handled = true;
        var entry = _entry;
        var index = _timer is null ? null : RowAt(e.GetPosition(_rows).Y)?.Index;
        Cancel();
        if (entry is not null && index.HasValue && index != _startIndex) move(entry, index.Value);
    }

    private void LostCapture(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _pointer) Cancel();
    }

    private void KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Cancel();
    }

    internal void Cancel()
    {
        if (_pointer is not { } pointer) return;
        _pointer = null;
        _timer?.Stop();
        _timer = null;
        if (_marker.Parent is AdornerLayer layer) layer.Children.Remove(_marker);
        AdornerLayer.SetAdornedElement(_marker, null);
        _entry = null;
        _rows = null;
        grid.RemoveHandler(InputElement.PointerMovedEvent, Drag);
        grid.RemoveHandler(InputElement.PointerReleasedEvent, Release);
        grid.PointerCaptureLost -= LostCapture;
        grid.RemoveHandler(InputElement.KeyDownEvent, KeyDown);
        if (pointer.Captured == grid) pointer.Capture(null);
    }
}
