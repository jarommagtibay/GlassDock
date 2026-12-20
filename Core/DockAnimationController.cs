using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace GlassDock.Core;

/// <summary>
/// Pure GPU RenderTransform animation engine for macOS-style hover magnification
/// (neighbor falloff + horizontal spread + spring physics, ~180-220ms settle)
/// and launch bounce animations.
/// Subscribes to CompositionTarget.Rendering ONLY while animations are active
/// and unsubscribes completely when settled so idle CPU stays at 0%.
/// </summary>
public sealed class DockAnimationController : IDisposable
{
    private const double InfluenceSlots = 2.4;
    private const double SpringStiffness = 380.0; // Settles in ~180-220ms with crisp spring feel
    private const double SpringDamping = 26.0;    // Slight playful overshoot (< 4%), no wobble
    private const double BounceDurationSeconds = 0.62;
    private const double BounceHeightDip = 18.0;

    private readonly List<AnimatedSlot> _slots = [];
    private readonly Stopwatch _clock = new();

    private bool _isRunning;
    private bool _isHovering;
    private double _pointerXInHost;
    private double _maxScale = 1.6;
    private double _baseIconSize = 48.0;
    private double _lastTimestampSeconds;
    private bool _disposed;

    private sealed class AnimatedSlot
    {
        public required object Key { get; init; }
        public required FrameworkElement SlotElement { get; init; }
        public required ScaleTransform ScaleTransform { get; init; }
        public required TranslateTransform TranslateTransform { get; init; }

        public double RestCenterX { get; set; }
        public double CurrentScale { get; set; } = 1.0;
        public double TargetScale { get; set; } = 1.0;
        public double ScaleVelocity { get; set; }

        public double CurrentOffsetX { get; set; }
        public double TargetOffsetX { get; set; }
        public double OffsetXVelocity { get; set; }

        public double BounceStartSeconds { get; set; } = -1.0;
        public bool IsBouncing { get; set; }
    }

    public void Configure(double baseIconSize, double maxMagnificationScale)
    {
        _baseIconSize = Math.Clamp(baseIconSize, 32.0, 72.0);
        _maxScale = Math.Clamp(maxMagnificationScale, 1.0, 2.0);
    }

    public void RegisterSlot(
        object key,
        FrameworkElement slotElement,
        ScaleTransform scaleTransform,
        TranslateTransform translateTransform)
    {
        if (_disposed) return;

        // Replace existing slot if re-registered
        _slots.RemoveAll(s => ReferenceEquals(s.Key, key) || ReferenceEquals(s.SlotElement, slotElement));

        _slots.Add(new AnimatedSlot
        {
            Key = key,
            SlotElement = slotElement,
            ScaleTransform = scaleTransform,
            TranslateTransform = translateTransform
        });
    }

    public void UnregisterSlot(object key)
    {
        _slots.RemoveAll(s => ReferenceEquals(s.Key, key));
    }

    public void ClearSlots()
    {
        _slots.Clear();
        StopLoop();
    }

    /// <summary>
    /// Recomputes each slot's resting center X relative to the dock content host.
    /// Call only when layout/items change — never during hover frames.
    /// </summary>
    public void RefreshSlotCenters(UIElement hostVisual)
    {
        foreach (var slot in _slots)
        {
            if (!slot.SlotElement.IsLoaded || slot.SlotElement.ActualWidth <= 0) continue;
            try
            {
                Point pt = slot.SlotElement.TranslatePoint(
                    new Point(slot.SlotElement.ActualWidth / 2.0, 0),
                    hostVisual);
                slot.RestCenterX = pt.X;
            }
            catch
            {
                // Element not yet connected to visual tree.
            }
        }
    }

    public void UpdatePointer(double pointerXInHost, UIElement hostVisual)
    {
        if (_disposed || _slots.Count == 0) return;

        if (!_isHovering)
        {
            RefreshSlotCenters(hostVisual);
        }

        _isHovering = true;
        _pointerXInHost = pointerXInHost;
        ComputeHoverTargets();
        EnsureLoopRunning();
    }

    public void EndPointerHover()
    {
        if (_disposed) return;

        _isHovering = false;
        foreach (var slot in _slots)
        {
            slot.TargetScale = 1.0;
            slot.TargetOffsetX = 0.0;
        }

        EnsureLoopRunning();
    }

    /// <summary>
    /// Plays a macOS-style two-hop launch bounce on the specified item's icon.
    /// </summary>
    public void TriggerBounce(object key)
    {
        if (_disposed) return;

        var slot = _slots.FirstOrDefault(s => ReferenceEquals(s.Key, key));
        if (slot is null) return;

        if (!_clock.IsRunning)
        {
            _clock.Start();
            _lastTimestampSeconds = _clock.Elapsed.TotalSeconds;
        }

        slot.IsBouncing = true;
        slot.BounceStartSeconds = _clock.Elapsed.TotalSeconds;
        EnsureLoopRunning();
    }

    private void ComputeHoverTargets()
    {
        if (_maxScale <= 1.01)
        {
            foreach (var slot in _slots)
            {
                slot.TargetScale = 1.0;
                slot.TargetOffsetX = 0.0;
            }
            return;
        }

        // Order slots left-to-right by resting center for clean neighbor spacing
        var ordered = _slots.OrderBy(s => s.RestCenterX).ToList();
        double slotPitch = _baseIconSize + 14.0;
        double influenceRadius = slotPitch * InfluenceSlots;

        // 1. Raised-cosine bell curve scale for hovered icon + neighbors
        foreach (var slot in ordered)
        {
            double dist = Math.Abs(slot.RestCenterX - _pointerXInHost);
            if (dist < influenceRadius)
            {
                double t = dist / influenceRadius;
                double weight = 0.5 * (1.0 + Math.Cos(Math.PI * t));
                slot.TargetScale = 1.0 + ((_maxScale - 1.0) * weight);
            }
            else
            {
                slot.TargetScale = 1.0;
            }
        }

        // 2. Proportional outward horizontal spread (pure TranslateTransform.X, zero layout change)
        // Compute cumulative extra half-widths so magnified icons don't collide,
        // centered around the pointer so the rest of the dock stays anchored.
        int n = ordered.Count;
        double[] rawOffsets = new double[n];
        double running = 0.0;
        const double spreadFactor = 0.42;

        for (int i = 0; i < n; i++)
        {
            double extra = (ordered[i].TargetScale - 1.0) * _baseIconSize * spreadFactor;
            rawOffsets[i] = running + (extra * 0.5);
            running += extra;
        }

        // Center shift so left icons nudge slightly left and right icons nudge slightly right
        double totalExtra = running;
        double halfShift = totalExtra * 0.5;

        for (int i = 0; i < n; i++)
        {
            // Softly clamp edge displacement so end icons stay gracefully within the glass pill
            ordered[i].TargetOffsetX = Math.Clamp(rawOffsets[i] - halfShift, -16.0, 16.0);
        }
    }

    private void EnsureLoopRunning()
    {
        if (_isRunning || _disposed) return;

        if (!_clock.IsRunning)
        {
            _clock.Start();
        }

        _lastTimestampSeconds = _clock.Elapsed.TotalSeconds;
        _isRunning = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopLoop()
    {
        if (!_isRunning) return;

        _isRunning = false;
        CompositionTarget.Rendering -= OnRendering;
        _clock.Reset();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            StopLoop();
            return;
        }

        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTimestampSeconds, 0.001, 0.033);
        _lastTimestampSeconds = now;

        bool anyActive = false;

        foreach (var slot in _slots)
        {
            // Spring integration for scale
            double scaleForce = (slot.TargetScale - slot.CurrentScale) * SpringStiffness;
            slot.ScaleVelocity = (slot.ScaleVelocity + (scaleForce * dt)) * Math.Exp(-SpringDamping * dt);
            slot.CurrentScale += slot.ScaleVelocity * dt;
            if (slot.CurrentScale < 0.95) slot.CurrentScale = 0.95;

            // Spring integration for horizontal spread
            double offsetForce = (slot.TargetOffsetX - slot.CurrentOffsetX) * SpringStiffness;
            slot.OffsetXVelocity = (slot.OffsetXVelocity + (offsetForce * dt)) * Math.Exp(-SpringDamping * dt);
            slot.CurrentOffsetX += slot.OffsetXVelocity * dt;

            // Hover lift (gentle float above dock rim proportional to magnification)
            double liftY = -Math.Max(0.0, slot.CurrentScale - 1.0) * 6.5;

            // Launch bounce (two crisp decaying parabolic hops)
            double bounceY = 0.0;
            if (slot.IsBouncing)
            {
                double elapsed = now - slot.BounceStartSeconds;
                if (elapsed >= BounceDurationSeconds)
                {
                    slot.IsBouncing = false;
                }
                else
                {
                    double p = elapsed / BounceDurationSeconds;
                    if (p < 0.62)
                    {
                        // First primary hop
                        double hop = p / 0.62;
                        bounceY = -Math.Sin(hop * Math.PI) * BounceHeightDip;
                    }
                    else
                    {
                        // Second smaller settle hop
                        double hop = (p - 0.62) / 0.38;
                        bounceY = -Math.Sin(hop * Math.PI) * (BounceHeightDip * 0.38);
                    }
                    anyActive = true;
                }
            }

            // Apply pure GPU transforms
            slot.ScaleTransform.ScaleX = slot.CurrentScale;
            slot.ScaleTransform.ScaleY = slot.CurrentScale;
            slot.TranslateTransform.X = slot.CurrentOffsetX;
            slot.TranslateTransform.Y = liftY + bounceY;

            bool scaleMoving = Math.Abs(slot.TargetScale - slot.CurrentScale) > 0.0012
                            || Math.Abs(slot.ScaleVelocity) > 0.008;
            bool offsetMoving = Math.Abs(slot.TargetOffsetX - slot.CurrentOffsetX) > 0.08
                             || Math.Abs(slot.OffsetXVelocity) > 0.4;

            if (scaleMoving || offsetMoving)
            {
                anyActive = true;
            }
            else if (!_isHovering && !slot.IsBouncing)
            {
                // Snap cleanly to identity
                slot.CurrentScale = slot.TargetScale;
                slot.ScaleVelocity = 0.0;
                slot.CurrentOffsetX = slot.TargetOffsetX;
                slot.OffsetXVelocity = 0.0;
                slot.ScaleTransform.ScaleX = 1.0;
                slot.ScaleTransform.ScaleY = 1.0;
                slot.TranslateTransform.X = 0.0;
                slot.TranslateTransform.Y = 0.0;
            }
        }

        // Completely stop the render loop once idle (even if mouse rests stationary over dock after settling!)
        if (!anyActive)
        {
            StopLoop();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopLoop();
        _slots.Clear();
    }
}
