using System.Reflection;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Options;
using MapRegionizer.Rendering;
using MapRegionizer.Rendering.ImageSharp;
using MapRegionizer.Runner;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace MapRegionizer.Core.Tests;

public sealed class RenderingApiBoundaryTests
{
    [Fact]
    public void RenderingPublicApiDoesNotExposeBackendTypes()
    {
        var leaks = FindBackendPublicApiLeaks(typeof(MapImageRenderer).Assembly);
        Assert.Empty(leaks);
    }

    [Fact]
    public void RunnerPublicApiDoesNotExposeBackendTypes()
    {
        var leaks = FindBackendPublicApiLeaks(typeof(MapGenerationRunner).Assembly);
        Assert.Empty(leaks);
    }

    [Fact]
    public void NeutralAndImageSharpMaskReadersProduceIdenticalMasks()
    {
        var rgba = new byte[3 * 2 * 4];
        SetPixel(rgba, 3, 0, 0, new RgbaColor(255, 255, 255, 255));
        SetPixel(rgba, 3, 2, 1, new RgbaColor(255, 255, 255, 255));

        var rendered = new RenderedImage(3, 2, rgba);
        using var pngStream = new MemoryStream(rendered.ToPngBytes());
        using var imageSharp = rendered.ToImageSharp();

        var fromBuffer = ImageMaskReader.ReadRgba32At(3, 2, rgba, 10, 20);
        var fromStream = ImageMaskReader.ReadAt(pngStream, 10, 20);
        var fromImageSharp = ImageSharpMaskReader.ReadAt(imageSharp, 10, 20);

        Assert.Equal(fromImageSharp.Window, fromBuffer.Window);
        Assert.Equal(fromImageSharp.Window, fromStream.Window);
        Assert.Equal(fromImageSharp.LandPoints, fromBuffer.LandPoints);
        Assert.Equal(fromImageSharp.LandPoints, fromStream.LandPoints);
    }

    [Fact]
    public void NeutralAndImageSharpRenderersProduceIdenticalPixels()
    {
        var landPoints = new HashSet<GridPoint>();
        for (var y = 1; y < 7; y++)
        {
            for (var x = 1; x < 7; x++)
                landPoints.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(8, 8, landPoints);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 42 });
        session.RunUntil(MapDataKeys.Regions);

        var options = new MapRenderOptions
        {
            Scale = 2,
            LandColor = RgbaColor.FromRgb(240, 235, 220),
            WaterColor = RgbaColor.FromRgb(30, 80, 140),
            RegionBorderColor = RgbaColor.Black
        };

        var neutral = MapImageRenderer.Render(session.CurrentMap, options);
        using var directImageSharp = MapImageSharpRenderer.Render(session.CurrentMap, options);
        var roundTripped = directImageSharp.ToRenderedImage();

        Assert.Equal(directImageSharp.Width, neutral.Width);
        Assert.Equal(directImageSharp.Height, neutral.Height);
        Assert.True(neutral.GetPixelBytes().SequenceEqual(roundTripped.GetPixelBytes()));

        using var converted = neutral.ToImageSharp();
        Assert.Equal(neutral.Width, converted.Width);
        Assert.Equal(neutral.Height, converted.Height);
        Assert.Equal(neutral.GetPixel(0, 0), converted[0, 0].ToRgbaColor());
    }

    [Fact]
    public void RenderedImageAndMapRendererEncodeValidAvif()
    {
        var landPoints = new HashSet<GridPoint>();
        for (var y = 1; y < 7; y++)
        {
            for (var x = 1; x < 7; x++)
                landPoints.Add(new GridPoint(x, y));
        }

        var mask = new MapMask(8, 8, landPoints);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 42 });
        session.RunUntil(MapDataKeys.Regions);

        var rendered = MapImageRenderer.Render(session.CurrentMap, new MapRenderOptions { Scale = 2 });
        var lossyAvif = rendered.ToAvifBytes(new AvifEncodeOptions { Quality = 75 });
        var losslessAvif = rendered.ToAvifBytes(new AvifEncodeOptions { Lossless = true });

        AssertAvifContainer(lossyAvif);
        AssertAvifContainer(losslessAvif);

        var tempDir = Path.Combine(Path.GetTempPath(), $"mapregionizer-avif-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var avifPath = Path.Combine(tempDir, "result.avif");
            MapImageRenderer.RenderToFile(session.CurrentMap, avifPath, new MapRenderOptions { Scale = 2 });
            AssertAvifContainer(File.ReadAllBytes(avifPath));

            var paths = MapGenerationArtifactWriter.BuildArtifactPaths(tempDir, session.CurrentMap, RenderedImageFormat.Avif);
            Assert.EndsWith(".avif", paths.ResultImage, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AvifEncodeOptionsRejectInvalidQuality()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncodeOptions { Quality = -1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncodeOptions { Quality = 101 }.Validate());
    }

    private static void AssertAvifContainer(byte[] bytes)
    {
        Assert.True(bytes.Length > 16, "AVIF output is unexpectedly small.");
        var boxType = System.Text.Encoding.ASCII.GetString(bytes, 4, 4);
        var majorBrand = System.Text.Encoding.ASCII.GetString(bytes, 8, 4);
        Assert.Equal("ftyp", boxType);
        Assert.True(majorBrand is "avif" or "avis" or "mif1", $"Unexpected AVIF major brand '{majorBrand}'.");
    }

    private static void SetPixel(byte[] buffer, int width, int x, int y, RgbaColor color)
    {
        var offset = (y * width + x) * 4;
        buffer[offset] = color.R;
        buffer[offset + 1] = color.G;
        buffer[offset + 2] = color.B;
        buffer[offset + 3] = color.A;
    }

    private static List<string> FindBackendPublicApiLeaks(Assembly assembly)
    {
        var leaks = new List<string>();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var type in assembly.GetExportedTypes())
        {
            CheckType(type.BaseType, $"{type.FullName} : base", leaks);
            foreach (var iface in type.GetInterfaces())
                CheckType(iface, $"{type.FullName} : interface", leaks);

            foreach (var field in type.GetFields(flags))
                CheckType(field.FieldType, $"{type.FullName}.{field.Name}", leaks);

            foreach (var property in type.GetProperties(flags))
                CheckType(property.PropertyType, $"{type.FullName}.{property.Name}", leaks);

            foreach (var ctor in type.GetConstructors(flags))
            {
                foreach (var parameter in ctor.GetParameters())
                    CheckType(parameter.ParameterType, $"{type.FullName}.ctor({parameter.Name})", leaks);
            }

            foreach (var method in type.GetMethods(flags))
            {
                CheckType(method.ReturnType, $"{type.FullName}.{method.Name}() return", leaks);
                foreach (var parameter in method.GetParameters())
                    CheckType(parameter.ParameterType, $"{type.FullName}.{method.Name}({parameter.Name})", leaks);
            }
        }

        return leaks;
    }

    private static void CheckType(Type? type, string location, List<string> leaks)
    {
        if (type is null)
            return;

        if (type.Namespace?.StartsWith("SixLabors", StringComparison.Ordinal) == true ||
            type.Assembly.GetName().Name?.StartsWith("SixLabors", StringComparison.Ordinal) == true ||
            type.Namespace?.StartsWith("Meziantou", StringComparison.Ordinal) == true ||
            type.Assembly.GetName().Name?.StartsWith("Meziantou", StringComparison.Ordinal) == true)
        {
            leaks.Add($"{location} -> {type.FullName}");
        }

        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
                CheckType(arg, $"{location}<{arg.Name}>", leaks);
        }

        if (type.HasElementType)
            CheckType(type.GetElementType(), location, leaks);
    }
}
