namespace LiveCore.Core;

/// <summary>The program format every source is scaled to (BGRA frames).</summary>
public sealed record OutputFormat(int Width, int Height, int Fps)
{
    public int Stride => Width * 4;
    public int FrameBytes => Stride * Height;

    /// <summary>ffmpeg filter that letterboxes any input into this format at a constant frame rate.</summary>
    public string ScaleFilter =>
        $"scale={Width}:{Height}:force_original_aspect_ratio=decrease,pad={Width}:{Height}:(ow-iw)/2:(oh-ih)/2,fps={Fps},format=bgra";
}
