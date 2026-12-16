namespace ZXSpectrum48K.Spectrum;

public sealed class SpectrumDisplay
{
    public const int Width = 352;
    public const int Height = 296;
    public const int ScreenLeft = 48;
    public const int ScreenTop = 52;

    private const int FirstVisibleTState = Spectrum48K.FirstScreenTState
        - ScreenTop * Spectrum48K.TStatesPerLine - ScreenLeft / 2;

    private static readonly uint[] NormalColours =
    [
        0xff000000, 0xff0000cd, 0xffcd0000, 0xffcd00cd,
        0xff00cd00, 0xff00cdcd, 0xffcdcd00, 0xffcdcdcd
    ];

    private static readonly uint[] BrightColours =
    [
        0xff000000, 0xff0000ff, 0xffff0000, 0xffff00ff,
        0xff00ff00, 0xff00ffff, 0xffffff00, 0xffffffff
    ];

    internal static int BitmapAddress(int row) => 0x4000 | ((row & 0xc0) << 5) | ((row & 7) << 8) | ((row & 0x38) << 2);
    internal static int AttributeAddress(int row) => 0x5800 + (row >> 3) * 32;

    public static void Render(SpectrumBus bus, long frameNumber, Span<uint> pixels) =>
        Render(bus, frameNumber, pixels, []);

    internal static void Render(SpectrumBus bus, long frameNumber, Span<uint> pixels, ReadOnlySpan<byte> screenBytes)
    {
        if (pixels.Length < Width * Height)
            throw new ArgumentException("The frame buffer is too small.", nameof(pixels));

        RenderBorder(bus, frameNumber, pixels[..(Width * Height)]);
        bool flashPhase = (frameNumber & 31) >= 16;

        for (int y = 0; y < 192; y++)
        {
            int bitmapAddress = BitmapAddress(y);
            int attributeAddress = AttributeAddress(y);
            int destination = (ScreenTop + y) * Width + ScreenLeft;

            for (int column = 0; column < 32; column++)
            {
                int cell = (y * 32 + column) * 2;
                byte bitmap = screenBytes.IsEmpty ? bus.ReadMemory((ushort)(bitmapAddress + column)) : screenBytes[cell];
                byte attribute = screenBytes.IsEmpty ? bus.ReadMemory((ushort)(attributeAddress + column)) : screenBytes[cell + 1];
                uint[] palette = (attribute & 0x40) != 0 ? BrightColours : NormalColours;
                uint ink = palette[attribute & 7];
                uint paper = palette[(attribute >> 3) & 7];

                if ((attribute & 0x80) != 0 && flashPhase)
                    (ink, paper) = (paper, ink);

                for (int bit = 0; bit < 8; bit++)
                    pixels[destination + column * 8 + bit] = (bitmap & (0x80 >> bit)) != 0 ? ink : paper;
            }
        }
    }

    private static void RenderBorder(SpectrumBus bus, long frameNumber, Span<uint> pixels)
    {
        var changes = bus.BorderChanges;
        uint colour = NormalColours[bus.FrameStartBorderColour];
        if (changes.Count == 0)
        {
            pixels.Fill(colour);
            return;
        }

        int change = 0;
        long lineStart = frameNumber * Spectrum48K.TStatesPerFrame + FirstVisibleTState;
        for (int y = 0; y < Height; y++, lineStart += Spectrum48K.TStatesPerLine)
        {
            Span<uint> line = pixels.Slice(y * Width, Width);
            int x = 0;
            while (change < changes.Count && changes[change].TState < lineStart + Width / 2)
            {
                var borderChange = changes[change++];
                int nextX = (int)Math.Max(0, (borderChange.TState - lineStart) * 2);
                line[x..nextX].Fill(colour);
                colour = NormalColours[borderChange.Colour];
                x = nextX;
            }

            line[x..].Fill(colour);
        }
    }
}
