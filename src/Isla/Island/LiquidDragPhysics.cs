namespace Isla.Island;

/// <summary>Result of pulling a docked Notch before it snaps free into Floating mode.</summary>
public readonly record struct LiquidPullState(
    double Tension,
    double OffsetX,
    double OffsetY,
    double ScaleX,
    double ScaleY,
    double TopCornerRatio,
    bool ShouldBreakAway);

/// <summary>
/// Geometry for the concave cubic-Bézier "slime neck" connecting the top screen edge
/// (y = 0) to the stretching or docking pill inside the 440x240 island window.
/// </summary>
public readonly record struct LiquidBridgeShape(
    bool IsVisible,
    double TopCenterX,
    double TopHalfWidth,
    double WaistCenterX,
    double WaistHalfWidth,
    double BottomCenterX,
    double BottomHalfWidth,
    double AttachY);

/// <summary>
/// Pure, allocation-free liquid drag physics: rubber-band Notch pull-off with a
/// pinching metaball neck, 2D critically-damped position spring, and underdamped
/// velocity-driven squash-and-stretch + micro-tilt that settles cleanly to zero CPU.
/// </summary>
public sealed class LiquidDragPhysics
{
    public const double BreakawayDistance = 42.0;
    public const double MaxPullOffsetY = 26.0;
    public const double MaxPullOffsetX = 36.0;
    public const double DockBridgeRangeDip = 26.0;

    private const double PositionOmega = 28.0;
    private const double PositionZeta = 0.88;
    private const double ScaleOmega = 24.0;
    private const double ScaleZeta = 0.52;
    private const double PullBackOmega = 26.0;
    private const double PullBackZeta = 0.55;
    private const double MaxVelocityScaleDelta = 0.07;
    private const double MaxSkewDegrees = 3.5;

    public double PosX { get; private set; }
    public double PosY { get; private set; }
    public double VelX { get; private set; }
    public double VelY { get; private set; }

    public double ScaleX { get; private set; } = 1.0;
    public double ScaleY { get; private set; } = 1.0;
    public double ScaleVelX { get; private set; }
    public double ScaleVelY { get; private set; }
    public double SkewX { get; private set; }

    public double PullDx { get; private set; }
    public double PullDy { get; private set; }
    public double PullVelX { get; private set; }
    public double PullVelY { get; private set; }

    /// <summary>Snaps the position spring to an exact pixel location and resets deformation.</summary>
    public void SnapTo(double x, double y)
    {
        PosX = x;
        PosY = y;
        VelX = 0;
        VelY = 0;
        ScaleX = 1.0;
        ScaleY = 1.0;
        ScaleVelX = 0;
        ScaleVelY = 0;
        SkewX = 0;
    }

    /// <summary>Seeds the early-release pullback spring from the user's current pull delta (DIPs).</summary>
    public void BeginPullBack(double dxDip, double dyDip)
    {
        PullDx = dxDip;
        PullDy = dyDip;
        PullVelX = 0;
        PullVelY = 0;
    }

    /// <summary>Steps the early-release pullback spring toward (0, 0). Returns true once settled.</summary>
    public bool StepPullBack(double dtSeconds)
    {
        var dt = ClampDt(dtSeconds);
        var subSteps = dt > 0.016 ? 2 : 1;
        var h = dt / subSteps;

        for (var i = 0; i < subSteps; i++)
        {
            var x = PullDx;
            var vx = PullVelX;
            StepSpring(ref x, ref vx, 0.0, PullBackOmega, PullBackZeta, h);
            PullDx = x;
            PullVelX = vx;

            var y = PullDy;
            var vy = PullVelY;
            StepSpring(ref y, ref vy, 0.0, PullBackOmega, PullBackZeta, h);
            PullDy = y;
            PullVelY = vy;
        }

        if (Math.Abs(PullDx) < 0.35 && Math.Abs(PullDy) < 0.35
            && Math.Abs(PullVelX) < 4.0 && Math.Abs(PullVelY) < 4.0)
        {
            PullDx = 0;
            PullDy = 0;
            PullVelX = 0;
            PullVelY = 0;
            return true;
        }

        return false;
    }

    /// <summary>Subtle droplet recoil pop when the stretched liquid neck snaps free from the top edge.</summary>
    public void TriggerBreakawayBounce()
    {
        ScaleVelX += 2.2;
        ScaleVelY -= 2.2;
    }

    /// <summary>Soft horizontal merge squish as the pill gets absorbed back into the top Notch.</summary>
    public void TriggerDockMergeSquish()
    {
        ScaleVelX += 1.8;
        ScaleVelY -= 1.4;
    }

    /// <summary>Steps position, jelly squash-and-stretch, and micro-skew springs toward the target pixel coords.</summary>
    public void Step(double targetX, double targetY, double dpiScale, double dtSeconds)
    {
        var scale = dpiScale > 0 ? dpiScale : 1.0;
        var dt = ClampDt(dtSeconds);
        var subSteps = dt > 0.016 ? 2 : 1;
        var h = dt / subSteps;

        for (var i = 0; i < subSteps; i++)
        {
            var px = PosX;
            var vx = VelX;
            StepSpring(ref px, ref vx, targetX, PositionOmega, PositionZeta, h);
            PosX = px;
            VelX = vx;

            var py = PosY;
            var vy = VelY;
            StepSpring(ref py, ref vy, targetY, PositionOmega, PositionZeta, h);
            PosY = py;
            VelY = vy;

            var vxDip = VelX / scale;
            var vyDip = VelY / scale;

            var hStretch = Math.Clamp(Math.Abs(vxDip) / 2800.0, 0.0, 1.0) * MaxVelocityScaleDelta;
            var vStretch = Math.Clamp(Math.Abs(vyDip) / 2800.0, 0.0, 1.0) * MaxVelocityScaleDelta;
            var targetScaleX = Math.Clamp(1.0 + hStretch - vStretch * 0.70, 1.0 - MaxVelocityScaleDelta, 1.0 + MaxVelocityScaleDelta);
            var targetScaleY = Math.Clamp(1.0 + vStretch - hStretch * 0.70, 1.0 - MaxVelocityScaleDelta, 1.0 + MaxVelocityScaleDelta);

            var sx = ScaleX;
            var svx = ScaleVelX;
            StepSpring(ref sx, ref svx, targetScaleX, ScaleOmega, ScaleZeta, h);
            ScaleX = Math.Clamp(sx, 0.88, 1.12);
            ScaleVelX = svx;

            var sy = ScaleY;
            var svy = ScaleVelY;
            StepSpring(ref sy, ref svy, targetScaleY, ScaleOmega, ScaleZeta, h);
            ScaleY = Math.Clamp(sy, 0.88, 1.12);
            ScaleVelY = svy;

            var targetSkew = Math.Clamp(-vxDip / 550.0, -MaxSkewDegrees, MaxSkewDegrees);
            var skewBlend = 1.0 - Math.Exp(-18.0 * h);
            SkewX += (targetSkew - SkewX) * skewBlend;
        }
    }

    public bool IsSettled(double targetX, double targetY) =>
        Math.Abs(PosX - targetX) < 0.35
        && Math.Abs(PosY - targetY) < 0.35
        && Math.Abs(VelX) < 2.0
        && Math.Abs(VelY) < 2.0
        && Math.Abs(ScaleX - 1.0) < 0.002
        && Math.Abs(ScaleY - 1.0) < 0.002
        && Math.Abs(ScaleVelX) < 0.02
        && Math.Abs(ScaleVelY) < 0.02
        && Math.Abs(SkewX) < 0.05;

    /// <summary>
    /// Computes rubber-band Notch stretch before breakaway. Hand jitter inside
    /// <see cref="IslandGestures.ClickSlop"/> produces zero distortion.
    /// </summary>
    public static LiquidPullState ComputeNotchPull(double dxDip, double dyDip)
    {
        var downPull = Math.Max(0.0, dyDip);
        var sidePull = Math.Abs(dxDip);
        var rawPull = Math.Sqrt(downPull * downPull + sidePull * sidePull * 0.45);

        if (rawPull <= IslandGestures.ClickSlop)
        {
            return new LiquidPullState(0, 0, 0, 1.0, 1.0, 0, ShouldBreakAway: false);
        }

        var effectiveSpan = BreakawayDistance - IslandGestures.ClickSlop;
        var tension = Math.Clamp((rawPull - IslandGestures.ClickSlop) / effectiveSpan, 0.0, 1.0);
        var shouldBreakAway = rawPull >= BreakawayDistance;

        const double k = 2.2;
        var ease = (1.0 - Math.Exp(-k * tension)) / (1.0 - Math.Exp(-k));
        var verticalBias = 0.35 + 0.65 * (downPull / Math.Max(1e-6, rawPull));
        var offsetY = MaxPullOffsetY * ease * verticalBias;
        var offsetX = Math.Clamp(dxDip * 0.35, -MaxPullOffsetX, MaxPullOffsetX) * ease;

        var scaleX = 1.0 - 0.05 * tension;
        var scaleY = 1.0 + 0.08 * tension;
        var topCornerRatio = Math.Clamp((tension - 0.20) / 0.65, 0.0, 1.0);

        return new LiquidPullState(tension, offsetX, offsetY, scaleX, scaleY, topCornerRatio, shouldBreakAway);
    }

    /// <summary>
    /// Computes the symmetric concave Bézier neck connecting y = 0 to the pill body.
    /// Terminates inside the pill so there is never a seam between neck and pill.
    /// </summary>
    public static LiquidBridgeShape ComputeBridge(
        double windowCenterX,
        double pillOffsetX,
        double pillOffsetY,
        double pillWidth,
        double pillHeight,
        double tension)
    {
        var t = Math.Clamp(tension, 0.0, 1.0);
        if (pillOffsetY <= 1.0 || t <= 0.02)
        {
            return new LiquidBridgeShape(false, windowCenterX, 0, windowCenterX, 0, windowCenterX, 0, 0);
        }

        var topCenterX = windowCenterX + pillOffsetX * 0.25;
        var bottomCenterX = windowCenterX + pillOffsetX;
        var waistCenterX = Lerp(topCenterX, bottomCenterX, 0.52);

        var topHalfW = Lerp(pillWidth * 0.50, pillWidth * 0.16, t);
        var bottomHalfW = Lerp(pillWidth * 0.48, pillWidth * 0.14, t);
        var waistHalfW = Math.Max(4.5, Lerp(pillWidth * 0.44, 4.5, t * t));
        var attachY = pillOffsetY + pillHeight * 0.48;

        return new LiquidBridgeShape(
            IsVisible: true,
            TopCenterX: topCenterX,
            TopHalfWidth: topHalfW,
            WaistCenterX: waistCenterX,
            WaistHalfWidth: waistHalfW,
            BottomCenterX: bottomCenterX,
            BottomHalfWidth: bottomHalfW,
            AttachY: attachY);
    }

    private static double ClampDt(double dtSeconds) =>
        double.IsFinite(dtSeconds) ? Math.Clamp(dtSeconds, 0.001, 0.033) : 1.0 / 60.0;

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static void StepSpring(ref double x, ref double v, double target, double omega, double zeta, double dt)
    {
        var accel = omega * omega * (target - x) - 2.0 * zeta * omega * v;
        v += accel * dt;
        x += v * dt;
    }
}
