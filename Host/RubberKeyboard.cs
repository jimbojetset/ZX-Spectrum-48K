using static ZXSpectrum48K.Host.KeyboardLayout;
using ZXSpectrum48K.Spectrum;

namespace ZXSpectrum48K.Host;

internal sealed class RubberKeyboard(Sdl.Rect bounds)
{
    private readonly Key[] keys = ScaleKeys(bounds);
    private Key? heldKey;
    private bool released, capsShift, symbolShift;

    public ReadOnlySpan<Key> Keys => keys;

    public bool Press(int x, int y)
    {
        foreach (Key key in keys)
        {
            if (x < key.X || y < key.Y || x >= key.X + key.Width || y >= key.Y + key.Height)
                continue;

            if (key is { Row: 0, Bit: 0 })
                capsShift = !capsShift;
            else if (key is { Row: 7, Bit: 1 })
                symbolShift = !symbolShift;
            else
            {
                heldKey = key;
                released = false;
            }
            return true;
        }
        return false;
    }

    public void Release() => released = heldKey.HasValue;

    public bool FinishFrame()
    {
        // A quick click can arrive as two SDL events before the ROM scans the matrix.
        if (!released)
            return false;
        Clear();
        return true;
    }

    public void Clear()
    {
        heldKey = null;
        released = capsShift = symbolShift = false;
    }

    public void Apply(SpectrumBus bus)
    {
        if (capsShift) bus.SetKey(0, 0, true);
        if (symbolShift) bus.SetKey(7, 1, true);
        if (heldKey is { } key) bus.SetKey(key.Row, key.Bit, true);
    }

    private static Key[] ScaleKeys(Sdl.Rect bounds)
    {
        var scaled = new Key[Artwork.Length];
        double scaleX = (double)bounds.Width / ImageWidth;
        double scaleY = (double)bounds.Height / ImageHeight;
        for (int i = 0; i < Artwork.Length; i++)
        {
            Key key = Artwork[i];
            int left = (int)Math.Round(key.X * scaleX);
            int top = (int)Math.Round(key.Y * scaleY);
            int right = (int)Math.Round((key.X + key.Width) * scaleX);
            int bottom = (int)Math.Round((key.Y + key.Height) * scaleY);
            scaled[i] = new Key(key.Row, key.Bit, bounds.X + left, bounds.Y + top, right - left, bottom - top);
        }
        return scaled;
    }
}
