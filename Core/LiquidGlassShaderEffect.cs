using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace GlassDock.Core;

/// <summary>
/// Tier B Apple Liquid Glass (iOS 26 / macOS 26 Tahoe style) WPF HLSL ps_3_0 ShaderEffect.
/// Compiles once at runtime via system d3dcompiler_47.dll into a cached PixelShader:
/// - Smooth 9-tap Gaussian blur over the 1/4-res downsampled desktop capture
/// - Rounded-rectangle SDF edge refraction (strongest at curved glass rim, zero in flat center)
/// - Subtle ~1px chromatic aberration along the refracted rim
/// - Saturation (+18%) and luminance lift inside the glass + curved Fresnel inner-edge light
/// - Smoothly animated adaptive tint blend
/// Falls back cleanly (IsSupported == false) if d3dcompiler_47.dll or ps_3_0 fails.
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

    public static readonly DependencyProperty BlurRadiusProperty =
        DependencyProperty.Register(
            nameof(BlurRadius),
            typeof(double),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(1.0, PixelShaderConstantCallback(2)));

    public static readonly DependencyProperty RefractionStrengthProperty =
        DependencyProperty.Register(
            nameof(RefractionStrength),
            typeof(double),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(1.0, PixelShaderConstantCallback(3)));

    public static readonly DependencyProperty TintColorProperty =
        DependencyProperty.Register(
            nameof(TintColor),
            typeof(Color),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(Color.FromArgb(0x38, 0x18, 0x1A, 0x22), PixelShaderConstantCallback(4)));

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

    public double BlurRadius
    {
        get => (double)GetValue(BlurRadiusProperty);
        set => SetValue(BlurRadiusProperty, value);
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

    public LiquidGlassShaderEffect()
    {
        var shader = CompiledShader.Value
            ?? throw new InvalidOperationException("LiquidGlassShaderEffect is not supported on this system.");

        PixelShader = shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(ResolutionProperty);
        UpdateShaderValue(CornerRadiusProperty);
        UpdateShaderValue(BlurRadiusProperty);
        UpdateShaderValue(RefractionStrengthProperty);
        UpdateShaderValue(TintColorProperty);
    }

    private const string HlslSource = """
        sampler2D input : register(s0);
        float2 Resolution : register(c0);
        float CornerRadius : register(c1);
        float BlurRadius : register(c2);
        float RefractionStrength : register(c3);
        float4 TintColor : register(c4);

        float3 sampleBlurred(float2 uv, float2 stepUv)
        {
            float3 c = tex2D(input, uv).rgb * 0.24;
            c += tex2D(input, clamp(uv + float2(stepUv.x, 0.0), 0.002, 0.998)).rgb * 0.12;
            c += tex2D(input, clamp(uv - float2(stepUv.x, 0.0), 0.002, 0.998)).rgb * 0.12;
            c += tex2D(input, clamp(uv + float2(0.0, stepUv.y), 0.002, 0.998)).rgb * 0.12;
            c += tex2D(input, clamp(uv - float2(0.0, stepUv.y), 0.002, 0.998)).rgb * 0.12;
            c += tex2D(input, clamp(uv + float2(stepUv.x, stepUv.y), 0.002, 0.998)).rgb * 0.07;
            c += tex2D(input, clamp(uv + float2(-stepUv.x, stepUv.y), 0.002, 0.998)).rgb * 0.07;
            c += tex2D(input, clamp(uv + float2(stepUv.x, -stepUv.y), 0.002, 0.998)).rgb * 0.07;
            c += tex2D(input, clamp(uv + float2(-stepUv.x, -stepUv.y), 0.002, 0.998)).rgb * 0.07;
            return c;
        }

        float4 main(float2 uv : TEXCOORD) : COLOR
        {
            float2 res = max(Resolution, float2(4.0, 4.0));
            float2 invRes = 1.0 / res;
            float2 halfSize = res * 0.5;
            float r = clamp(CornerRadius, 2.0, min(halfSize.x, halfSize.y) - 1.0);

            // Signed distance from rounded rectangle perimeter (in DIPs)
            float2 p = (uv - 0.5) * res;
            float2 q = abs(p) - (halfSize - r);
            float sd = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            float distFromEdge = max(0.0, -sd);

            // Analytic outward edge normal
            float2 sgn = float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
            float2 cornerVec = max(q, 0.0);
            float cornerLen = length(cornerVec);
            float2 normal = (cornerLen > 0.001)
                ? (sgn * (cornerVec / cornerLen))
                : ((q.x > q.y) ? float2(sgn.x, 0.0) : float2(0.0, sgn.y));

            // Curved lens rim band (strongest right at the perimeter, zero in flat interior)
            float rimWidth = clamp(r * 0.85, 10.0, 18.0);
            float rim = 1.0 - smoothstep(0.0, rimWidth, distFromEdge);
            float rimCurve = rim * rim;

            // Convex glass lens refraction displacement
            float refractPx = RefractionStrength * 9.0 * rimCurve;
            float2 refractUv = clamp(uv - normal * (refractPx * invRes), 0.002, 0.998);

            // Soft optical blur scaled by BlurRadius
            float2 blurStep = max(1.0, BlurRadius * 4.2) * invRes;
            float3 glassRgb = sampleBlurred(refractUv, blurStep);

            // Subtle ~1.2px RGB chromatic aberration strictly on the refracted rim
            float2 caShift = normal * (1.35 * rimCurve * RefractionStrength) * invRes;
            float rimR = tex2D(input, clamp(refractUv + caShift, 0.002, 0.998)).r;
            float rimB = tex2D(input, clamp(refractUv - caShift, 0.002, 0.998)).b;
            float caMix = rimCurve * 0.55;
            glassRgb.r = lerp(glassRgb.r, rimR, caMix);
            glassRgb.b = lerp(glassRgb.b, rimB, caMix);

            // Vibrancy (saturation +18%) and crisp glass brightness lift (+5%)
            float luma = dot(glassRgb, float3(0.299, 0.587, 0.114));
            glassRgb = lerp(float3(luma, luma, luma), glassRgb, 1.18);
            glassRgb = saturate(glassRgb * 1.05 + float3(0.015, 0.015, 0.018));

            // Curved Fresnel inner rim highlight (top-left lit glass edge)
            float lightBias = saturate(dot(-normal, normalize(float2(0.55, 0.83))) * 0.5 + 0.5);
            float fresnel = pow(rim, 3.0) * (0.10 + 0.16 * lightBias);
            glassRgb = saturate(glassRgb + fresnel);

            // Adaptive tint blend (smoothly animated on CPU over 300ms)
            float3 finalRgb = lerp(glassRgb, TintColor.rgb, saturate(TintColor.a));
            return float4(finalRgb, 1.0);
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
            // Dynamically load d3dcompiler_47.dll and unload it immediately after compiling
            // so the ~25 MB HLSL compiler DLL does not stay resident in working set RAM.
            if (!NativeLibrary.TryLoad("d3dcompiler_47.dll", out compilerLib))
            {
                Logger.Warn("d3dcompiler_47.dll not found; falling back to Frosted Tier A.");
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
            Logger.Warn($"Liquid Glass shader unavailable (falling back to Frosted Tier A): {ex.Message}");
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
