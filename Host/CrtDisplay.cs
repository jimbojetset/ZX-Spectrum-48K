namespace ZXSpectrum48K.Host;

internal sealed class CrtDisplay
{
    private const float HorizontalCurvature = 0.03f;
    private const float VerticalCurvature = 0.04f;
    private const float ScanlineDepth = 0.049f;
    private readonly int sourceWidth;
    private readonly int sourceLength;
    private readonly CrtSample[] samples;

    public int OutputWidth { get; }
    public int OutputHeight { get; }

    public CrtDisplay(int width, int height)
    {
        sourceWidth = width;
        sourceLength = width * height;
        OutputWidth = width * 2;
        OutputHeight = height * 2;
        samples = new CrtSample[OutputWidth * OutputHeight];

        for (int y = 0; y < OutputHeight; y++)
        {
            float screenY = (2f * (y + 0.5f) / OutputHeight) - 1f;
            for (int x = 0; x < OutputWidth; x++)
            {
                float screenX = (2f * (x + 0.5f) / OutputWidth) - 1f;
                float sourceX = screenX * (1f + HorizontalCurvature * screenY * screenY);
                float sourceY = screenY * (1f + VerticalCurvature * screenX * screenX);
                int destination = y * OutputWidth + x;

                if (MathF.Abs(sourceX) > 1f || MathF.Abs(sourceY) > 1f)
                {
                    samples[destination] = new CrtSample(-1, 0, 0, 0);
                    continue;
                }

                float pixelX = Math.Clamp((sourceX + 1f) * 0.5f * width - 0.5f, 0f, width - 1);
                float pixelY = Math.Clamp((sourceY + 1f) * 0.5f * height - 0.5f, 0f, height - 1);
                int x0 = Math.Min((int)pixelX, width - 2);
                int y0 = Math.Min((int)pixelY, height - 2);
                ushort xWeight = EdgeWeight(pixelX - x0);
                ushort yWeight = EdgeWeight(pixelY - y0);

                // Keep the scanline pitch tied to the Spectrum raster, even at double resolution.
                float scanline = 1f - ScanlineDepth * 0.5f * (1f - MathF.Cos(MathF.PI * pixelY));
                float radiusSquared = screenX * screenX + screenY * screenY;
                float glassShade = Math.Clamp(1.03f - 0.13f * radiusSquared, 0.75f, 1.03f);
                ushort brightness = (ushort)MathF.Round(256f * scanline * glassShade);
                samples[destination] = new CrtSample(y0 * width + x0, xWeight, yWeight, brightness);
            }
        }
    }

    // Blend across one output pixel at each edge, leaving the centre of a one-pixel stroke solid.
    private static ushort EdgeWeight(float fraction) =>
        (ushort)Math.Clamp(MathF.Round((fraction - 0.25f) * 512f), 0f, 256f);

    public void Render(ReadOnlySpan<uint> source, Span<uint> destination)
    {
        if (source.Length < sourceLength || destination.Length < samples.Length)
            throw new ArgumentException("The CRT frame buffer has the wrong size.");

        for (int index = 0; index < samples.Length; index++)
        {
            ref readonly CrtSample sample = ref samples[index];
            int offset = sample.Source;
            if (offset < 0)
            {
                destination[index] = 0xff000000;
                continue;
            }

            uint topLeft = source[offset];
            uint topRight = source[offset + 1];
            uint bottomLeft = source[offset + sourceWidth];
            uint bottomRight = source[offset + sourceWidth + 1];
            int brightness = sample.Brightness;
            // Most of the border and character paper is flat colour, even after the warp.
            if (topLeft == topRight && topLeft == bottomLeft && topLeft == bottomRight)
            {
                destination[index] = 0xff000000u |
                    (uint)Shade((int)(topLeft >> 16) & 0xff, brightness) << 16 |
                    (uint)Shade((int)(topLeft >> 8) & 0xff, brightness) << 8 |
                    (uint)Shade((int)topLeft & 0xff, brightness);
                continue;
            }

            int red = Shade(Interpolate(topLeft, topRight, bottomLeft, bottomRight, 16, sample), brightness);
            int green = Shade(Interpolate(topLeft, topRight, bottomLeft, bottomRight, 8, sample), brightness);
            int blue = Shade(Interpolate(topLeft, topRight, bottomLeft, bottomRight, 0, sample), brightness);
            destination[index] = 0xff000000u | (uint)(red << 16) | (uint)(green << 8) | (uint)blue;
        }
    }

    private static int Interpolate(uint topLeft, uint topRight, uint bottomLeft, uint bottomRight,
        int shift, CrtSample sample)
    {
        int inverseX = 256 - sample.XWeight;
        int inverseY = 256 - sample.YWeight;
        int top = ((int)(topLeft >> shift) & 0xff) * inverseX +
                  ((int)(topRight >> shift) & 0xff) * sample.XWeight;
        int bottom = ((int)(bottomLeft >> shift) & 0xff) * inverseX +
                     ((int)(bottomRight >> shift) & 0xff) * sample.XWeight;
        return (top * inverseY + bottom * sample.YWeight + 32_768) >> 16;
    }

    private static int Shade(int colour, int brightness) =>
        Math.Min(255, (colour * brightness + 128) >> 8);

    private readonly struct CrtSample(int source, ushort xWeight, ushort yWeight, ushort brightness)
    {
        public readonly int Source = source;
        public readonly ushort XWeight = xWeight;
        public readonly ushort YWeight = yWeight;
        public readonly ushort Brightness = brightness;
    }
}
