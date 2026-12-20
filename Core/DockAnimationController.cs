using GlassDock.Models;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace GlassDock.Core;

/// <summary>
/// Pure GPU RenderTransform animation engine for macOS-style hover magnification
/// (2.5-icon cosine falloff, critically damped spring: 180ms in / 220ms out,
/// zero layout re-measure per frame) and 3-hop 600ms launch bounce (24px peak).
/// Respects Windows "Animation effects" (instant transitions when disabled)
/// and completely unsubscribes from CompositionTarget.Rendering when idle (0% CPU).
/// </summary>
public sealed class DockAnimationController : IDisposable
{
    private const double InfluenceSlots = 2.5;
    private const double SpringInOmega = 25.0;   // Critically damped ~180ms settle
    private const double SpringOutOmega = 20.5;  // Critically damped ~220ms settle
    private const double BounceDurationSeconds = 0.60;
    private const double BouncePeakDip = 24.0;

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
        public TranslateTransform? DotTranslateTransform { get; init; }

        public double RestCenterX;
        public double CurrentScale = 1.0;
        public double TargetScale = 1.0;
        public double ScaleVelocity;

        public double CurrentOffsetX;
        public double TargetOffsetX;
        public double OffsetXVelocity;

        public double BounceStartSeconds = -1.0;
        public bool IsBouncing;

        public double AbsorbStartSeconds = -1.0;
        public bool IsAbsorbing;
    }

    private double _spacing;
    private DockPosition _edge;
    private bool Vertical => _edge != DockPosition.Bottom;

    public void Configure(double baseIconSize, double maxMagnificationScale, double spacing, DockPosition edge)
    {
        _edge = edge;
        _spacing = spacing;
        _baseIconSize = Math.Clamp(baseIconSize, 32.0, 72.0);
        _maxScale = Math.Clamp(maxMagnificationScale, 1.0, 2.0);
    }

    public void RegisterSlot(
        object key,
        FrameworkElement slotElement,
        ScaleTransform scaleTransform,
        TranslateTransform translateTransform,
        TranslateTransform? dotTranslateTransform = null)
    {
        if (_disposed) return;

        _slots.RemoveAll(s => ReferenceEquals(s.Key, key) || ReferenceEquals(s.SlotElement, slotElement));
        _slots.Add(new AnimatedSlot
        {
            Key = key,
            SlotElement = slotElement,
            ScaleTransform = scaleTransform,
            TranslateTransform = translateTransform,
            DotTranslateTransform = dotTranslateTransform
        });
    }

    public void UnregisterSlot(object key) => _slots.RemoveAll(s => ReferenceEquals(s.Key, key));

    public void ClearSlots()
    {
        _slots.Clear();
        StopLoop();
    }

    public void RefreshSlotCenters(UIElement hostVisual)
    {
        foreach (var slot in _slots)
        {
            if (!slot.SlotElement.IsLoaded || slot.SlotElement.ActualWidth <= 0) continue;
            try
            {
                Point pt = slot.SlotElement.TranslatePoint(
                    new Point(slot.SlotElement.ActualWidth / 2.0, slot.SlotElement.ActualHeight / 2.0),
                    hostVisual);
                slot.RestCenterX = (Vertical ? pt.Y : pt.X) - slot.CurrentOffsetX;
            }
            catch
            {
                // Visual not yet attached.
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

        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            SnapAllToTargets();
            return;
        }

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

        if (!GlassWindowHelper.AreAnimationsEnabled())
        {
            SnapAllToTargets();
            return;
        }

        EnsureLoopRunning();
    }

    /// <summary>
    /// Plays a 3-hop decreasing launch bounce (total 600ms, 24px peak) on the target icon.
    /// Skipped gracefully if Windows "Animation effects" is turned off.
    /// </summary>
    public void TriggerBounce(object key)
    {
        if (_disposed || !GlassWindowHelper.AreAnimationsEnabled()) return;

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

    /// <summary>
    /// Plays a close "absorb" pulse: compresses scale to 0.88 over 90ms, then springs back to 1.0 (~210ms).
    /// Respects Windows Animation effects and fully stops at idle.
    /// </summary>
    public void TriggerAbsorb(object key)
    {
        if (_disposed || !GlassWindowHelper.AreAnimationsEnabled()) return;

        var slot = _slots.FirstOrDefault(s => ReferenceEquals(s.Key, key));
        if (slot is null) return;

        if (!_clock.IsRunning)
        {
            _clock.Start();
            _lastTimestampSeconds = _clock.Elapsed.TotalSeconds;
        }

        slot.IsAbsorbing = true;
        slot.AbsorbStartSeconds = _clock.Elapsed.TotalSeconds;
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

        var ordered = _slots.OrderBy(s => s.RestCenterX).ToList();
        double slotPitch = _baseIconSize + _spacing;
        double influenceRadius = slotPitch * InfluenceSlots;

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

        // Smooth outward neighbor spacing via pure TranslateTransform.X (zero layout pass)
        int n = ordered.Count;
        double[] rawOffsets = new double[n];
        double running = 0.0;
        const double spreadFactor = 0.44;

        for (int i = 0; i < n; i++)
        {
            double extra = (ordered[i].TargetScale - 1.0) * _baseIconSize * spreadFactor;
            rawOffsets[i] = running + (extra * 0.5);
            running += extra;
        }

        double halfShift = running * 0.5;
        for (int i = 0; i < n; i++)
        {
            ordered[i].TargetOffsetX = Math.Clamp(rawOffsets[i] - halfShift, -18.0, 18.0);
        }
    }

    internal void TestApplyPointerImmediate(double pointerCoord, double[] restCenters)
    {
        for (int i = 0; i < Math.Min(_slots.Count, restCenters.Length); i++)
        {
            _slots[i].RestCenterX = restCenters[i];
        }
        _isHovering = true;
        _pointerXInHost = pointerCoord;
        ComputeHoverTargets();
        SnapAllToTargets();
    }

    internal void TestResetImmediate()
    {
        _isHovering = false;
        foreach (var s in _slots) { s.TargetScale = 1.0; s.TargetOffsetX = 0.0; }
        SnapAllToTargets();
    }

    private void SnapAllToTargets()
    {
        StopLoop();
        foreach (var slot in _slots)
        {
            slot.CurrentScale = slot.TargetScale;
            slot.ScaleVelocity = 0;
            slot.CurrentOffsetX = slot.TargetOffsetX;
            slot.OffsetXVelocity = 0;
            slot.IsBouncing = false;

            double liftY = -Math.Max(0.0, slot.CurrentScale - 1.0) * 6.0;
            slot.ScaleTransform.ScaleX = slot.CurrentScale;
            slot.ScaleTransform.ScaleY = slot.CurrentScale;
            slot.TranslateTransform.X = Vertical ? (_edge == DockPosition.Left ? -1 : 1) * (liftY) : slot.CurrentOffsetX;
            slot.TranslateTransform.Y = Vertical ? slot.CurrentOffsetX : liftY;
            ApplyDotOffset(slot, slot.CurrentOffsetX);
        }
    }

    private void ApplyDotOffset(AnimatedSlot slot, double axisOffset)
    {
        if (slot.DotTranslateTransform is null) return;
        slot.DotTranslateTransform.X = Vertical ? 0.0 : axisOffset;
        slot.DotTranslateTransform.Y = Vertical ? axisOffset : 0.0;
    }

    private void EnsureLoopRunning()
    {
        if (_isRunning || _disposed) return;

        if (!_clock.IsRunning) _clock.Start();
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

        // Critically damped spring: 180ms in (hovering), 220ms out (leaving)
        double omega = _isHovering ? SpringInOmega : SpringOutOmega;
        double exp = Math.Exp(-omega * dt);

        bool anyActive = false;

        foreach (var slot in _slots)
        {
            // Analytical critically damped spring step (zero overshoot, zero neighbor jitter)
            StepCriticallyDamped(slot.TargetScale, ref slot.CurrentScale, ref slot.ScaleVelocity, omega, dt, exp);
            if (slot.CurrentScale < 0.98) slot.CurrentScale = 0.98;

            StepCriticallyDamped(slot.TargetOffsetX, ref slot.CurrentOffsetX, ref slot.OffsetXVelocity, omega, dt, exp);

            double liftY = -Math.Max(0.0, slot.CurrentScale - 1.0) * 6.0;

            // 3 decreasing parabolic hops over 600ms (24px -> 13px -> 6px)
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
                    if (p < 0.48)
                    {
                        bounceY = -Math.Sin((p / 0.48) * Math.PI) * BouncePeakDip;
                    }
                    else if (p < 0.78)
                    {
                        bounceY = -Math.Sin(((p - 0.48) / 0.30) * Math.PI) * (BouncePeakDip * 0.54);
                    }
                    else
                    {
                        bounceY = -Math.Sin(((p - 0.78) / 0.22) * Math.PI) * (BouncePeakDip * 0.25);
                    }
                    anyActive = true;
                }
            }

            // Close absorb pulse: 0..90ms compress 1.0 -> 0.88, 90..300ms spring 0.88 -> 1.0
            double absorbMult = 1.0;
            if (slot.IsAbsorbing)
            {
                double elapsed = now - slot.AbsorbStartSeconds;
                if (elapsed >= 0.30)
                {
                    slot.IsAbsorbing = false;
                }
                else if (elapsed < 0.09)
                {
                    double t = elapsed / 0.09;
                    double ease = 1.0 - Math.Pow(1.0 - t, 2.0);
                    absorbMult = 1.0 - (0.12 * ease);
                    anyActive = true;
                }
                else
                {
                    double t = (elapsed - 0.09) / 0.21;
                    // Damped spring overshoot back to 1.0
                    double spring = 1.0 - (Math.Exp(-6.0 * t) * Math.Cos(t * Math.PI * 1.35));
                    absorbMult = 0.88 + (0.12 * spring);
                    anyActive = true;
                }
            }

            double finalScale = slot.CurrentScale * absorbMult;
            slot.ScaleTransform.ScaleX = finalScale;
            slot.ScaleTransform.ScaleY = finalScale;
            slot.TranslateTransform.X = Vertical ? (_edge == DockPosition.Left ? -1 : 1) * (liftY + bounceY) : slot.CurrentOffsetX;
            slot.TranslateTransform.Y = Vertical ? slot.CurrentOffsetX : liftY + bounceY;
            ApplyDotOffset(slot, slot.CurrentOffsetX);

            bool scaleMoving = Math.Abs(slot.TargetScale - slot.CurrentScale) > 0.001
                            || Math.Abs(slot.ScaleVelocity) > 0.006;
            bool offsetMoving = Math.Abs(slot.TargetOffsetX - slot.CurrentOffsetX) > 0.06
                             || Math.Abs(slot.OffsetXVelocity) > 0.3;

            if (scaleMoving || offsetMoving)
            {
                anyActive = true;
            }
            else if (!_isHovering && !slot.IsBouncing && !slot.IsAbsorbing)
            {
                slot.CurrentScale = 1.0;
                slot.ScaleVelocity = 0.0;
                slot.CurrentOffsetX = 0.0;
                slot.OffsetXVelocity = 0.0;
                slot.ScaleTransform.ScaleX = 1.0;
                slot.ScaleTransform.ScaleY = 1.0;
                slot.TranslateTransform.X = 0.0;
                slot.TranslateTransform.Y = 0.0;
                ApplyDotOffset(slot, 0.0);
            }
        }

        if (!anyActive)
        {
            StopLoop();
        }
    }

    private static void StepCriticallyDamped(
        double target,
        ref double current,
        ref double velocity,
        double omega,
        double dt,
        double exp)
    {
        double delta = current - target;
        double temp = (velocity + (omega * delta)) * dt;
        velocity = (velocity - (omega * temp)) * exp;
        current = target + ((delta + temp) * exp);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopLoop();
        _slots.Clear();
    }
}
