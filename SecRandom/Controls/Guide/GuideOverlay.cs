using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using SecRandom.Helpers;

namespace SecRandom.Controls.Guide;

/// <summary>Positions one teaching card in the visible client area and points to its anchor.</summary>
internal sealed class GuideOverlay : Panel
{
    private const double Inset = 12;
    private const double Gap = 18;
    private Control _card;
    private Control? _target;
    private readonly ArrowVisual _arrow;
    private Rect? _anchor;
    private Rect? _targetAnchor;
    private Rect? _departureAnchor;
    private Rect _cardBounds;
    private Rect _destination;
    private Rect _departure;
    private Size _lastSize;
    private long _animationStart;
    private bool _framePending;
    private bool _contentChanged = true;
    private bool _hasPlacement;
    private Control? _outgoingCard;

    internal bool IsTransitioning { get; private set; }
    private const double TransitionSeconds = 0.28;

    public GuideOverlay(Control card, Control? target)
    {
        _card = card;
        _target = target;
        _arrow = new ArrowVisual(this) { IsHitTestVisible = false };
        Children.Add(_arrow);
        Children.Add(card);
        ClipToBounds = true;
    }

    public void ShowCard(Control card, Control? target)
    {
        if (_outgoingCard is not null)
            Children.Remove(_outgoingCard);
        _outgoingCard = _card;
        // A retiring card must never invoke commands for a previous line.
        _outgoingCard.IsHitTestVisible = false;
        _outgoingCard.IsEnabled = false;
        _outgoingCard.IsVisible = true;
        _card = card;
        _target = target;
        _contentChanged = true;
        Children.Add(card);
        InvalidateMeasure();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LayoutUpdated += OnLayoutUpdated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdated;
        IsTransitioning = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (GetAnchor(Bounds.Size) != _targetAnchor)
            InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _card.Measure(new Size(Math.Max(0, availableSize.Width - 2 * Inset),
            Math.Max(0, availableSize.Height - 2 * Inset)));
        return _card.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var targetAnchor = GetAnchor(finalSize);
        var area = new Rect(finalSize).Deflate(Math.Min(Inset, Math.Min(finalSize.Width, finalSize.Height) / 2));
        var size = new Size(Math.Min(_card.DesiredSize.Width, area.Width), Math.Min(_card.DesiredSize.Height, area.Height));
        var destination = PlaceCard(area, size, targetAnchor);
        var anchorChanged = targetAnchor != _targetAnchor;
        if (_contentChanged || anchorChanged || destination != _destination || finalSize != _lastSize)
        {
            // Resizing must keep the card inside the new viewport immediately.
            var animate = !UiMotion.IsReduced && _hasPlacement && finalSize == _lastSize &&
                          (_contentChanged || anchorChanged);
            _departure = _cardBounds;
            _destination = destination;
            _departureAnchor = _anchor;
            _targetAnchor = targetAnchor;
            _lastSize = finalSize;
            _animationStart = Stopwatch.GetTimestamp();
            IsTransitioning = animate;
            _contentChanged = false;
            _hasPlacement = true;
            if (!animate)
                _anchor = targetAnchor;
        }

        var progress = IsTransitioning
            ? Math.Clamp(Stopwatch.GetElapsedTime(_animationStart).TotalSeconds / TransitionSeconds, 0, 1)
            : 1;
        var eased = 1 - Math.Pow(1 - progress, 3);
        _anchor = InterpolateAnchor(_departureAnchor, _targetAnchor, eased);
        _cardBounds = new Rect(
            _departure.X + (_destination.X - _departure.X) * eased,
            _departure.Y + (_destination.Y - _departure.Y) * eased,
            _departure.Width + (_destination.Width - _departure.Width) * eased,
            _departure.Height + (_destination.Height - _departure.Height) * eased);
        _card.Opacity = _outgoingCard is null ? 1 : eased;
        _arrow.Arrange(new Rect(finalSize));
        _card.Arrange(_cardBounds);
        if (_outgoingCard is { } outgoing)
        {
            outgoing.Opacity = 1 - eased;
            outgoing.Arrange(_cardBounds);
            if (progress >= 1)
            {
                Children.Remove(outgoing);
                _outgoingCard = null;
            }
        }
        IsTransitioning = progress < 1;
        if (IsTransitioning && !_framePending && TopLevel.GetTopLevel(this) is { } topLevel)
        {
            _framePending = true;
            topLevel.RequestAnimationFrame(_ =>
            {
                _framePending = false;
                if (this.IsAttachedToVisualTree() && IsTransitioning)
                    InvalidateArrange();
            });
        }
        _arrow.InvalidateVisual();
        return finalSize;
    }

    private static Rect? InterpolateAnchor(Rect? from, Rect? to, double progress)
    {
        if (from is not { } start || to is not { } end)
            return progress < 1 ? startIfAvailable(from, to) : to;

        return new Rect(
            start.X + (end.X - start.X) * progress,
            start.Y + (end.Y - start.Y) * progress,
            start.Width + (end.Width - start.Width) * progress,
            start.Height + (end.Height - start.Height) * progress);

        static Rect? startIfAvailable(Rect? start, Rect? end) => start ?? end;
    }

    private Rect? GetAnchor(Size size)
    {
        if (_target?.TranslatePoint(default, this) is not { } origin)
            return null;

        // A scrolled settings row can be only partly visible. Point to the portion inside its viewport.
        var visible = new Rect(origin, _target.Bounds.Size).Intersect(new Rect(size));
        foreach (var ancestor in _target.GetVisualAncestors())
        {
            if (ancestor.ClipToBounds && ancestor.TranslatePoint(default, this) is { } clipOrigin)
                visible = visible.Intersect(new Rect(clipOrigin, ancestor.Bounds.Size));
        }

        return visible.Width > 0 && visible.Height > 0 ? visible : null;
    }

    private static Rect PlaceCard(Rect area, Size size, Rect? target)
    {
        if (target is not { } anchor)
            return new Rect(area.Center - new Vector(size.Width / 2, size.Height / 2), size);

        var right = new Point(anchor.Right + Gap, anchor.Center.Y - size.Height / 2);
        var left = new Point(anchor.Left - Gap - size.Width, right.Y);
        var bottom = new Point(anchor.Center.X - size.Width / 2, anchor.Bottom + Gap);
        var top = new Point(bottom.X, anchor.Top - Gap - size.Height);
        var best = default(Rect);
        var smallestOverlap = double.PositiveInfinity;
        foreach (var position in new[] { right, left, bottom, top })
        {
            var candidate = new Rect(
                Math.Clamp(position.X, area.Left, area.Right - size.Width),
                Math.Clamp(position.Y, area.Top, area.Bottom - size.Height), size.Width, size.Height);
            var overlap = candidate.Intersect(anchor.Inflate(Gap - 1));
            var overlapArea = overlap.Width * overlap.Height;
            if (overlapArea == 0)
                return candidate;
            if (overlapArea >= smallestOverlap)
                continue;
            smallestOverlap = overlapArea;
            best = candidate;
        }

        return best;
    }

    private sealed class ArrowVisual(GuideOverlay owner) : Control
    {
        public override void Render(DrawingContext context) => owner.RenderArrow(context);
    }

    private void RenderArrow(DrawingContext context)
    {
        if (_anchor is not { } anchor || _cardBounds.Intersects(anchor))
            return;
        var color = Application.Current?.TryGetResource("SystemAccentColor", null, out var value) == true &&
                    value is Color accent ? accent : Colors.DodgerBlue;
        var cardSide = ClosestPoint(_cardBounds, anchor.Center);
        var targetSide = ClosestPoint(anchor, cardSide);
        var direction = new Vector(targetSide.X - cardSide.X, targetSide.Y - cardSide.Y);
        if (direction.Length < 8)
            return;
        direction /= direction.Length;
        var end = targetSide - direction * 2;
        var basePoint = end - direction * 7;
        var wing = new Vector(-direction.Y, direction.X) * 4;
        var pen = new Pen(new SolidColorBrush(color), 2, lineCap: PenLineCap.Round);
        context.DrawLine(pen, cardSide, end);
        context.DrawLine(pen, basePoint + wing, end);
        context.DrawLine(pen, basePoint - wing, end);
    }

    private static Point ClosestPoint(Rect bounds, Point point) =>
        new(Math.Clamp(point.X, bounds.Left, bounds.Right), Math.Clamp(point.Y, bounds.Top, bounds.Bottom));
}
