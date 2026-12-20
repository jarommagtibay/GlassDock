using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace GlassDock.Core;

/// <summary>
/// Apple Liquid Glass WPF HLSL ps_3_0 ShaderEffect (compiled once via d3dcompiler_47.dll and cached).
/// Renders a nearly clear optical glass body showing the real background sharply (1-2 px 5-tap blur),
/// a convex squircle bevel (~45% of half-height) that visibly bends and magnifies the padded backdrop
/// around the rim, ~1 px RGB chromatic dispersion on the rim only, dual specular rim lights (bright
/// top-left + softer bottom-right), subtle Fresnel brightening, faint inner rim shadow, gentle +10%
/// max local contrast protection, and SDF-antialiased rounded edges.
/// </summary>
public sealed class LiquidGlassShaderEffect : ShaderEffect
{
    private static readonly Lazy<PixelShader?> CompiledShader = new(CompilePixelShaderOnce);

    public static bool IsSupported => CompiledShader.Value is not null;

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(LiquidGlassShaderEffect), 0);

    public static readonly DependencyProperty ResolutionProperty =
        DependencyProperty.Register(
            nameof(Resolution),
            typeof(Size),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(new Size(400, 72), PixelShaderConstantCallback(0)));

    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(
            nameof(CornerRadius),
            typeof(double),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(24.0, PixelShaderConstantCallback(1)));

    public static readonly DependencyProperty ClarityProperty =
        DependencyProperty.Register(
            nameof(Clarity),
            typeof(double),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(1.2, PixelShaderConstantCallback(2)));

    public static readonly DependencyProperty RefractionStrengthProperty =
        DependencyProperty.Register(
            nameof(RefractionStrength),
            typeof(double),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(1.15, PixelShaderConstantCallback(3)));

    public static readonly DependencyProperty TintColorProperty =
        DependencyProperty.Register(
            nameof(TintColor),
            typeof(Color),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(Color.FromArgb(0x17, 0xF5, 0xF9, 0xFF), PixelShaderConstantCallback(4)));

    public static readonly DependencyProperty EdgeThicknessProperty =
        DependencyProperty.Register(
            nameof(EdgeThickness),
            typeof(double),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(0.45, PixelShaderConstantCallback(5)));

    public static readonly DependencyProperty HighlightStrengthProperty =
        DependencyProperty.Register(
            nameof(HighlightStrength),
            typeof(double),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(1.0, PixelShaderConstantCallback(6)));

    public static readonly DependencyProperty PillUvOffsetProperty =
        DependencyProperty.Register(
            nameof(PillUvOffset),
            typeof(Point),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(new Point(0.0, 0.0), PixelShaderConstantCallback(7)));

    public static readonly DependencyProperty PillUvScaleProperty =
        DependencyProperty.Register(
            nameof(PillUvScale),
            typeof(Size),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(new Size(1.0, 1.0), PixelShaderConstantCallback(8)));

    public static readonly DependencyProperty TextureSizeProperty =
        DependencyProperty.Register(
            nameof(TextureSize),
            typeof(Size),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(new Size(400, 72), PixelShaderConstantCallback(9)));

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public Size Resolution
    {
        get => (Size)GetValue(ResolutionProperty);
        set => SetValue(ResolutionProperty, value);
    }

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public double Clarity
    {
        get => (double)GetValue(ClarityProperty);
        set => SetValue(ClarityProperty, value);
    }

    public double RefractionStrength
    {
        get => (double)GetValue(RefractionStrengthProperty);
        set => SetValue(RefractionStrengthProperty, value);
    }

    public Color TintColor
    {
        get => (Color)GetValue(TintColorProperty);
        set => SetValue(TintColorProperty, value);
    }

    public double EdgeThickness
    {
        get => (double)GetValue(EdgeThicknessProperty);
        set => SetValue(EdgeThicknessProperty, value);
    }

    public double HighlightStrength
    {
        get => (double)GetValue(HighlightStrengthProperty);
        set => SetValue(HighlightStrengthProperty, value);
    }

    public Point PillUvOffset
    {
        get => (Point)GetValue(PillUvOffsetProperty);
        set => SetValue(PillUvOffsetProperty, value);
    }

    public Size PillUvScale
    {
        get => (Size)GetValue(PillUvScaleProperty);
        set => SetValue(PillUvScaleProperty, value);
    }

    public Size TextureSize
    {
        get => (Size)GetValue(TextureSizeProperty);
        set => SetValue(TextureSizeProperty, value);
    }

    public LiquidGlassShaderEffect()
    {
        var shader = CompiledShader.Value
            ?? throw new InvalidOperationException("LiquidGlassShaderEffect is not supported on this system.");

        PixelShader = shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(ResolutionProperty);
        UpdateShaderValue(CornerRadiusProperty);
        UpdateShaderValue(ClarityProperty);
        UpdateShaderValue(RefractionStrengthProperty);
        UpdateShaderValue(TintColorProperty);
        UpdateShaderValue(EdgeThicknessProperty);
        UpdateShaderValue(HighlightStrengthProperty);
        UpdateShaderValue(PillUvOffsetProperty);
        UpdateShaderValue(PillUvScaleProperty);
        UpdateShaderValue(TextureSizeProperty);
    }

    private const string HlslSource = """
        sampler2D input : register(s0);
        float2 Resolution : register(c0);
        float CornerRadius : register(c1);
        float Clarity : register(c2);
        float RefractionStrength : register(c3);
        float4 TintColor : register(c4);
        float EdgeThickness : register(c5);
        float HighlightStrength : register(c6);
        float2 PillUvOffset : register(c7);
        float2 PillUvScale : register(c8);
        float2 TextureSize : register(c9);

        float4 main(float2 uv : TEXCOORD) : COLOR
        {
            float2 res = max(Resolution, float2(4.0, 4.0));
            float2 halfSize = res * 0.5;
            float minHalf = min(halfSize.x, halfSize.y);
            float r = clamp(CornerRadius, 2.0, minHalf - 0.5);

            // Signed distance from rounded rectangle perimeter (in DIPs)
            float2 p = (uv - 0.5) * res;
            float2 q = abs(p) - (halfSize - r);
            float sd = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            float distFromEdge = max(0.0, -sd);

            // Smooth SDF antialiasing on outer border; alpha is 1.0 inside the rounded shape
            float shapeAlpha = saturate(0.5 - sd);

            // Analytic outward edge normal
            float2 sgn = float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
            float2 cornerVec = max(q, 0.0);
            float cornerLen = length(cornerVec);
            float2 normal = (cornerLen > 0.001)
                ? (sgn * (cornerVec / cornerLen))
                : ((q.x > q.y) ? float2(sgn.x, 0.0) : float2(0.0, sgn.y));

            // Convex squircle bevel (~45% of half-height): flat in center, steep at rim
            float band = max(4.0, minHalf * clamp(EdgeThickness, 0.15, 0.75));
            float t = saturate(1.0 - distFromEdge / band);
            float t2 = t * t;
            float t3 = t2 * t;
            float t4 = t2 * t2;
            float squircleSlope = t3 / pow(max(0.09, 1.0 - t4 * 0.91), 0.75);

            // Map pill UV into the +40px padded desktop texture so edge refraction samples real outside pixels
            float2 texInv = 1.0 / max(TextureSize, float2(4.0, 4.0));
            float2 baseTexUv = PillUvOffset + uv * PillUvScale;

            // Lens bend along edge normal (strongest at rim, zero in flat center) + subtle optical magnification
            float2 bendPx = normal * (squircleSlope * band * 0.56 * RefractionStrength);
            float2 centerMagPx = -p * (0.016 * RefractionStrength * (1.0 - t2));
            float2 sampleUv = clamp(baseTexUv + (bendPx + centerMagPx) * texInv, texInv, 1.0 - texInv);

            // Crisp 5-tap optical blur (1-2 px default) - preserves sharp background details
            float2 blurStep = max(0.0, Clarity) * texInv;
            float3 c0 = tex2D(input, sampleUv).rgb;
            float3 c1 = tex2D(input, clamp(sampleUv + float2( blurStep.x,  blurStep.y), texInv, 1.0 - texInv)).rgb;
            float3 c2 = tex2D(input, clamp(sampleUv + float2(-blurStep.x,  blurStep.y), texInv, 1.0 - texInv)).rgb;
            float3 c3 = tex2D(input, clamp(sampleUv + float2( blurStep.x, -blurStep.y), texInv, 1.0 - texInv)).rgb;
            float3 c4 = tex2D(input, clamp(sampleUv + float2(-blurStep.x, -blurStep.y), texInv, 1.0 - texInv)).rgb;
            float3 glass = c0 * 0.40 + (c1 + c2 + c3 + c4) * 0.15;

            // ~1 px RGB chromatic dispersion strictly on the refracted rim
            float dispWeight = saturate(t3) * saturate(RefractionStrength);
            float2 dispUv = normal * (1.15 * dispWeight) * texInv;
            float rSplit = tex2D(input, clamp(sampleUv + dispUv, texInv, 1.0 - texInv)).r;
            float bSplit = tex2D(input, clamp(sampleUv - dispUv, texInv, 1.0 - texInv)).b;
            glass.r = lerp(glass.r, rSplit, dispWeight * 0.85);
            glass.b = lerp(glass.b, bSplit, dispWeight * 0.85);

            // Subtle natural saturation lift (1.14, keeping colors true and lively)
            float luma = dot(glass, float3(0.2126, 0.7152, 0.0722));
            glass = saturate(lerp(luma.xxx, glass, 1.14));

            // Clear 6-12% tint + at most +10% local darkening/lightening ONLY where text contrast would fail
            float isDarkTint = 1.0 - step(0.5, TintColor.g);
            float conflict = lerp(1.0 - luma, luma, isDarkTint);
            float localProtect = smoothstep(0.60, 0.95, conflict) * 0.10;
            float3 body = lerp(glass, TintColor.rgb, saturate(TintColor.a + localProtect));

            // Dual specular rim lights: bright 1.5-2px top-left edge + fainter bottom-right edge
            float nDotTL = saturate(dot(normal, float2(-0.65, -0.76)));
            float nDotBR = saturate(dot(normal, float2( 0.65,  0.76)));
            float rimMask = 1.0 - smoothstep(0.0, 2.0, distFromEdge);
            float specRim = rimMask * (pow(nDotTL, 1.55) * 0.56 + pow(nDotBR, 2.0) * 0.24);

            // Subtle Fresnel brightening toward the rim + faint inner shadow just inside the rim
            float fresnel = pow(t, 2.6) * 0.11;
            float innerShadow = smoothstep(1.2, 3.0, distFromEdge) * (1.0 - smoothstep(3.0, 7.5, distFromEdge)) * 0.055;

            float3 finalRgb = saturate(body + (specRim + fresnel - innerShadow) * HighlightStrength);
            // Premultiplied alpha output for crisp WPF composition
            return float4(finalRgb * shapeAlpha, shapeAlpha);
        }
        """;

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private delegate int D3DCompileDelegate(
        [In] byte[] pSrcData,
        nuint SrcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string pSourceName,
        IntPtr pDefines,
        IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
        [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint Flags1,
        uint Flags2,
        out IntPtr ppCode,
        out IntPtr ppErrorMsgs);

    private static PixelShader? CompilePixelShaderOnce()
    {
        IntPtr compilerLib = IntPtr.Zero;
        try
        {
            if (!NativeLibrary.TryLoad("d3dcompiler_47.dll", out compilerLib))
            {
                Logger.Warn("d3dcompiler_47.dll not found; Liquid Glass shader unavailable.");
                return null;
            }

            IntPtr compileProc = NativeLibrary.GetExport(compilerLib, "D3DCompile");
            var d3dCompile = Marshal.GetDelegateForFunctionPointer<D3DCompileDelegate>(compileProc);

            byte[] srcBytes = Encoding.ASCII.GetBytes(HlslSource);
            int hr = d3dCompile(
                srcBytes,
                (nuint)srcBytes.Length,
                "LiquidGlass.hlsl",
                IntPtr.Zero,
                IntPtr.Zero,
                "main",
                "ps_3_0",
                0x8000, // D3DCOMPILE_OPTIMIZATION_LEVEL3
                0,
                out IntPtr codeBlob,
                out IntPtr errorBlob);

            if (hr != 0 || codeBlob == IntPtr.Zero)
            {
                string errText = ExtractBlobString(errorBlob);
                if (errorBlob != IntPtr.Zero) Marshal.Release(errorBlob);
                if (codeBlob != IntPtr.Zero) Marshal.Release(codeBlob);
                Logger.Warn($"Liquid Glass HLSL compilation failed (hr=0x{hr:X8}): {errText}");
                return null;
            }

            if (errorBlob != IntPtr.Zero) Marshal.Release(errorBlob);

            try
            {
                IntPtr ptr = GetBlobBufferPointer(codeBlob);
                int len = (int)GetBlobBufferSize(codeBlob);
                byte[] bytecode = new byte[len];
                Marshal.Copy(ptr, bytecode, 0, len);

                var ps = new PixelShader { ShaderRenderMode = ShaderRenderMode.Auto };
                ps.SetStreamSource(new MemoryStream(bytecode, writable: false));
                ps.Freeze();
                Logger.Info($"Liquid Glass ps_3_0 HLSL shader compiled successfully ({len} bytes).");
                return ps;
            }
            finally
            {
                Marshal.Release(codeBlob);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Liquid Glass shader unavailable: {ex.Message}");
            return null;
        }
        finally
        {
            if (compilerLib != IntPtr.Zero)
            {
                NativeLibrary.Free(compilerLib);
            }
        }
    }

    private static string ExtractBlobString(IntPtr blob)
    {
        if (blob == IntPtr.Zero) return string.Empty;
        try
        {
            IntPtr ptr = GetBlobBufferPointer(blob);
            int len = (int)GetBlobBufferSize(blob);
            return ptr != IntPtr.Zero && len > 0 ? Marshal.PtrToStringAnsi(ptr, len) ?? string.Empty : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    // ID3DBlob vtable: [0]=QueryInterface, [1]=AddRef, [2]=Release, [3]=GetBufferPointer, [4]=GetBufferSize
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr GetBufferPointerDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nuint GetBufferSizeDelegate(IntPtr self);

    private static IntPtr GetBlobBufferPointer(IntPtr blob)
    {
        IntPtr vtable = Marshal.ReadIntPtr(blob);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtable, IntPtr.Size * 3);
        var fn = Marshal.GetDelegateForFunctionPointer<GetBufferPointerDelegate>(fnPtr);
        return fn(blob);
    }

    private static nuint GetBlobBufferSize(IntPtr blob)
    {
        IntPtr vtable = Marshal.ReadIntPtr(blob);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtable, IntPtr.Size * 4);
        var fn = Marshal.GetDelegateForFunctionPointer<GetBufferSizeDelegate>(fnPtr);
        return fn(blob);
    }
}
