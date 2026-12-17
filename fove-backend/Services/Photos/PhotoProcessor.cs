using SkiaSharp;

namespace fove_backend.Services.Photos;

public record ProcessedPhoto(byte[] Jpeg, int Width, int Height);

/// <summary>
/// Turns an upload into a clean JPEG. The pixels are redrawn into a new file,
/// so GPS position, camera details and anything else hidden in the original
/// is left behind.
/// </summary>
public class PhotoProcessor
{
    private const int MaxEdge = 2048;
    private const long MaxPixels = 50_000_000;
    private const int JpegQuality = 85;

    // A large photo needs about 200 MB while open, and small servers have 512 MB,
    // so one at a time.
    private readonly SemaphoreSlim _slots = new(1);

    /// <summary>Returns null when the data is not a complete, supported image.</summary>
    public async Task<ProcessedPhoto?> ProcessAsync(
        byte[] upload,
        CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Process(upload), cancellationToken);
        }
        finally
        {
            _slots.Release();
        }
    }

    private static ProcessedPhoto? Process(byte[] upload)
    {
        using var data = SKData.CreateCopy(upload);
        using var codec = SKCodec.Create(data);

        // The format comes from the file's content, not its name or header.
        if (codec is null || codec.EncodedFormat is not (
                SKEncodedImageFormat.Jpeg or
                SKEncodedImageFormat.Png or
                SKEncodedImageFormat.Webp))
        {
            return null;
        }

        // Check the size before decoding: a tiny file can claim to be enormous.
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if ((long)width * height > MaxPixels)
        {
            return null;
        }

        using var colorSpace = SKColorSpace.CreateSrgb();
        using var source = new SKBitmap();
        if (!source.TryAllocPixels(new SKImageInfo(
                width,
                height,
                SKImageInfo.PlatformColorType,
                SKAlphaType.Premul,
                colorSpace)))
        {
            return null;
        }

        if (codec.GetPixels(source.Info, source.GetPixels()) != SKCodecResult.Success)
        {
            return null;
        }

        var origin = codec.EncodedOrigin;
        var sideways = origin is
            SKEncodedOrigin.LeftTop or
            SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or
            SKEncodedOrigin.LeftBottom;
        var (uprightWidth, uprightHeight) = sideways ? (height, width) : (width, height);

        var scale = Math.Min(1f, MaxEdge / (float)Math.Max(width, height));
        var outputWidth = Math.Max(1, (int)MathF.Round(uprightWidth * scale));
        var outputHeight = Math.Max(1, (int)MathF.Round(uprightHeight * scale));

        using var surface = SKSurface.Create(new SKImageInfo(
            outputWidth,
            outputHeight,
            SKImageInfo.PlatformColorType,
            SKAlphaType.Premul,
            colorSpace));
        using var image = SKImage.FromBitmap(source);

        // JPEG has no transparency, so see-through areas become white.
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale(
            outputWidth / (float)uprightWidth,
            outputHeight / (float)uprightHeight);
        surface.Canvas.Concat(Upright(origin, width, height));
        surface.Canvas.DrawImage(
            image,
            0,
            0,
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        using var result = surface.Snapshot();
        using var jpeg = result.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return new ProcessedPhoto(jpeg.ToArray(), outputWidth, outputHeight);
    }

    // Phones often store photos sideways plus a "rotate me" note. The note is
    // removed with the other hidden details, so apply the rotation here.
    private static SKMatrix Upright(SKEncodedOrigin origin, float w, float h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity
    };
}
