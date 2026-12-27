using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using ShotSense.Core.Native;

namespace ShotSense.App.Rendering;

/// <summary>
/// Zero-dependency GPU HLSL Pixel Shader 3.0 frosted glass + subtle liquid-edge refraction effect.
/// Compiled at runtime through Windows' built-in d3dcompiler_47.dll (no NuGet packages or fxc.exe needed).
/// Applied exclusively to small floating controls/pills over frozen captures.
/// </summary>
public sealed unsafe class LiquidGlassShaderEffect : ShaderEffect
{
    // Compact 13-tap disc Gaussian blur + subtle radial edge refraction + micro specular lift
    private const string HlslSource = """
        sampler2D input : register(s0);
        float4 texelAndStrength : register(c0); // x=1/w, y=1/h, z=blurRadiusPx, w=refractionAmount

        float4 main(float2 uv : TEXCOORD) : COLOR
        {
            float2 edge = uv * 2.0 - 1.0;
            float r2 = dot(edge, edge);
            // Subtle liquid refraction near pill edges (clamped safe)
            float2 refractUv = clamp(uv - edge * (r2 * texelAndStrength.w), 0.001, 0.999);
            float2 stepUv = texelAndStrength.xy * texelAndStrength.z;

            float4 c = tex2D(input, refractUv) * 0.20;
            c += tex2D(input, clamp(refractUv + float2( stepUv.x, 0), 0.001, 0.999)) * 0.10;
            c += tex2D(input, clamp(refractUv + float2(-stepUv.x, 0), 0.001, 0.999)) * 0.10;
            c += tex2D(input, clamp(refractUv + float2(0,  stepUv.y), 0.001, 0.999)) * 0.10;
            c += tex2D(input, clamp(refractUv + float2(0, -stepUv.y), 0.001, 0.999)) * 0.10;
            c += tex2D(input, clamp(refractUv + float2( stepUv.x * 0.7,  stepUv.y * 0.7), 0.001, 0.999)) * 0.08;
            c += tex2D(input, clamp(refractUv + float2(-stepUv.x * 0.7,  stepUv.y * 0.7), 0.001, 0.999)) * 0.08;
            c += tex2D(input, clamp(refractUv + float2( stepUv.x * 0.7, -stepUv.y * 0.7), 0.001, 0.999)) * 0.08;
            c += tex2D(input, clamp(refractUv + float2(-stepUv.x * 0.7, -stepUv.y * 0.7), 0.001, 0.999)) * 0.08;
            c += tex2D(input, clamp(refractUv + float2( stepUv.x * 1.4, 0), 0.001, 0.999)) * 0.02;
            c += tex2D(input, clamp(refractUv + float2(-stepUv.x * 1.4, 0), 0.001, 0.999)) * 0.02;
            c += tex2D(input, clamp(refractUv + float2(0,  stepUv.y * 1.4), 0.001, 0.999)) * 0.02;
            c += tex2D(input, clamp(refractUv + float2(0, -stepUv.y * 1.4), 0.001, 0.999)) * 0.02;

            // Subtle Fresnel top-rim sheen
            float fresnel = saturate((r2 - 0.55) * 0.35);
            c.rgb = saturate(c.rgb + fresnel * 0.04);
            return c;
        }
        """;

    private static readonly Lazy<PixelShader?> CompiledShader = new(TryCompileShader);

    public static bool IsSupported => CompiledShader.Value is not null;

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(LiquidGlassShaderEffect), 0);

    public static readonly DependencyProperty TexelAndStrengthProperty =
        DependencyProperty.Register(
            nameof(TexelAndStrength),
            typeof(System.Windows.Media.Media3D.Point4D),
            typeof(LiquidGlassShaderEffect),
            new UIPropertyMetadata(new System.Windows.Media.Media3D.Point4D(1.0 / 320.0, 1.0 / 48.0, 2.5, 0.012), PixelShaderConstantCallback(0)));

    public System.Windows.Media.Brush? Input
    {
        get => (System.Windows.Media.Brush?)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public System.Windows.Media.Media3D.Point4D TexelAndStrength
    {
        get => (System.Windows.Media.Media3D.Point4D)GetValue(TexelAndStrengthProperty);
        set => SetValue(TexelAndStrengthProperty, value);
    }

    public LiquidGlassShaderEffect(double width, double height, double blurRadiusPx = 2.6, double refraction = 0.012)
    {
        if (CompiledShader.Value is { } shader)
        {
            PixelShader = shader;
            UpdateShaderValue(InputProperty);
            TexelAndStrength = new System.Windows.Media.Media3D.Point4D(
                1.0 / Math.Max(1.0, width),
                1.0 / Math.Max(1.0, height),
                blurRadiusPx,
                refraction);
            UpdateShaderValue(TexelAndStrengthProperty);
        }
    }

    public void UpdateDimensions(double width, double height, double blurRadiusPx = 2.6, double refraction = 0.012)
    {
        TexelAndStrength = new System.Windows.Media.Media3D.Point4D(
            1.0 / Math.Max(1.0, width),
            1.0 / Math.Max(1.0, height),
            blurRadiusPx,
            refraction);
    }

    private static PixelShader? TryCompileShader()
    {
        nint codeBlob = 0;
        nint errBlob = 0;
        try
        {
            int hr = Win32Native.D3DCompile(
                HlslSource,
                (nuint)System.Text.Encoding.ASCII.GetByteCount(HlslSource),
                "LiquidGlass.hlsl",
                0,
                0,
                "main",
                "ps_3_0",
                0,
                0,
                out codeBlob,
                out errBlob);

            if (hr < 0 || codeBlob == 0)
                return null;

            // ID3DBlob vtable: 0..2 IUnknown, 3 GetBufferPointer, 4 GetBufferSize
            nint* vtbl = *(nint**)codeBlob;
            var getPtr = (delegate* unmanaged[Stdcall]<nint, nint>)vtbl[3];
            var getSize = (delegate* unmanaged[Stdcall]<nint, nuint>)vtbl[4];

            nint ptr = getPtr(codeBlob);
            int len = (int)getSize(codeBlob);
            if (ptr == 0 || len <= 0)
                return null;

            byte[] bytecode = new byte[len];
            Marshal.Copy(ptr, bytecode, 0, len);

            var ps = new PixelShader();
            using var ms = new MemoryStream(bytecode);
            ps.SetStreamSource(ms);
            ps.Freeze();
            return ps;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (codeBlob != 0) Marshal.Release(codeBlob);
            if (errBlob != 0) Marshal.Release(errBlob);
        }
    }
}
