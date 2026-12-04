using System;
using System.IO;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI.Framework.Content;

namespace StardewModdingAPI.Framework.ContentManagers;

/// <summary>SMAPI-NX: decodes PNG files with the managed StbImageSharp decoder bundled (internally) in MonoGame, for
/// platforms without a native SkiaSharp library (Nintendo Switch / mono-nx).</summary>
internal static class ManagedImageDecoder
{
    /// <summary>Whether SkiaSharp is unavailable and the managed decoder should be used.</summary>
    public static readonly bool IsNeeded = Environment.GetEnvironmentVariable("SMAPI_NX") == "1";

    private static readonly MethodInfo FromMemory;
    private static readonly object RgbaComponents;
    private static readonly PropertyInfo WidthProperty;
    private static readonly PropertyInfo HeightProperty;
    private static readonly PropertyInfo DataProperty;

    static ManagedImageDecoder()
    {
        Assembly monoGame = typeof(Texture2D).Assembly;
        Type resultType = monoGame.GetType("StbImageSharp.ImageResult", throwOnError: true)!;
        Type componentsType = monoGame.GetType("StbImageSharp.ColorComponents", throwOnError: true)!;
        FromMemory = resultType.GetMethod("FromMemory", BindingFlags.Public | BindingFlags.Static, null, [typeof(byte[]), componentsType], null)
            ?? throw new InvalidOperationException("Can't find StbImageSharp.ImageResult.FromMemory in MonoGame.");
        RgbaComponents = Enum.Parse(componentsType, "RedGreenBlueAlpha");
        WidthProperty = resultType.GetProperty("Width")!;
        HeightProperty = resultType.GetProperty("Height")!;
        DataProperty = resultType.GetProperty("Data")!;
    }

    /// <summary>SMAPI-NX launcher icall: decode a PNG with native stb_image into premultiplied RGBA (malloc'd buffer).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.InternalCall)]
    private static extern IntPtr NativeDecode(byte[] file, out int width, out int height);

    /// <summary>SMAPI-NX launcher icall: copy the decoded pixels into the array and free the native buffer.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.InternalCall)]
    private static extern void NativeCopy(IntPtr pixels, Color[] dest);

    /// <summary>Whether the native decoder is available (null = not checked yet).</summary>
    private static bool? HasNative;

    /// <summary>Decode an image file into premultiplied XNA colors (same output as the SkiaSharp path).</summary>
    public static RawTextureData Decode(FileInfo file)
    {
        byte[] bytes = File.ReadAllBytes(file.FullName);

        // native decoder in the SMAPI-NX launcher (much faster than the interpreted managed decoder)
        if (HasNative != false)
        {
            try
            {
                IntPtr native = NativeDecode(bytes, out int nw, out int nh);
                HasNative = true;
                if (native != IntPtr.Zero)
                {
                    var nativePixels = GC.AllocateUninitializedArray<Color>(nw * nh);
                    NativeCopy(native, nativePixels);
                    return new RawTextureData(nw, nh, nativePixels);
                }
                // invalid for stb_image: fall through to the managed decoder for the error message / odd formats
            }
            catch (Exception ex) when (ex is MissingMethodException or System.Security.SecurityException or EntryPointNotFoundException)
            {
                HasNative = false;  // older launcher without the icall
            }
        }

        object? result;
        try
        {
            result = FromMemory.Invoke(null, [bytes, RgbaComponents]);
        }
        catch (TargetInvocationException ex)
        {
            throw new InvalidDataException($"Failed to load {file.FullName}. This doesn't seem to be a valid PNG image.", ex.InnerException ?? ex);
        }
        if (result is null)
            throw new InvalidDataException($"Failed to load {file.FullName}. This doesn't seem to be a valid PNG image.");

        int width = (int)WidthProperty.GetValue(result)!;
        int height = (int)HeightProperty.GetValue(result)!;
        byte[] data = (byte[])DataProperty.GetValue(result)!;

        var pixels = GC.AllocateUninitializedArray<Color>(width * height);
        for (int i = 0, p = 0; i < pixels.Length; i++, p += 4)
        {
            int a = data[p + 3];
            pixels[i] = a == 0
                ? Color.Transparent
                : new Color(r: (data[p] * a + 127) / 255, g: (data[p + 1] * a + 127) / 255, b: (data[p + 2] * a + 127) / 255, alpha: a);
        }
        return new RawTextureData(width, height, pixels);
    }
}
