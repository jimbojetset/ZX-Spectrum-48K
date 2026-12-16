namespace ZXSpectrum48K.Host;

internal static class KeyboardLayout
{
    public const int ImageWidth = 1952, ImageHeight = 806;

    // The photographed keys are staggered and slope slightly upwards to the right.
    // Each rectangle is paired with its ULA half-row and bit.
    public static readonly Key[] Artwork =
    [
        new(3, 0, 72, 98, 130, 87), new(3, 1, 244, 98, 128, 86),
        new(3, 2, 415, 98, 128, 86), new(3, 3, 587, 97, 125, 86),
        new(3, 4, 757, 97, 123, 86), new(4, 4, 925, 96, 123, 85),
        new(4, 3, 1090, 96, 129, 85), new(4, 2, 1259, 95, 131, 86),
        new(4, 1, 1431, 94, 131, 86), new(4, 0, 1604, 93, 130, 86),

        new(2, 0, 160, 260, 129, 86), new(2, 1, 330, 260, 128, 85),
        new(2, 2, 502, 259, 126, 85), new(2, 3, 673, 258, 124, 85),
        new(2, 4, 841, 257, 124, 84), new(5, 4, 1008, 256, 126, 85),
        new(5, 3, 1175, 256, 130, 85), new(5, 2, 1346, 256, 132, 85),
        new(5, 1, 1519, 256, 130, 85), new(5, 0, 1690, 255, 131, 86),

        new(1, 0, 205, 420, 129, 87), new(1, 1, 374, 419, 127, 88),
        new(1, 2, 545, 418, 126, 88), new(1, 3, 715, 416, 125, 89),
        new(1, 4, 884, 415, 125, 88), new(6, 4, 1051, 415, 128, 88),
        new(6, 3, 1220, 416, 130, 88), new(6, 2, 1390, 416, 131, 88),
        new(6, 1, 1563, 416, 130, 88), new(6, 0, 1732, 415, 134, 88),

        new(0, 0, 75, 581, 174, 89), new(0, 1, 291, 580, 128, 89),
        new(0, 2, 460, 580, 126, 89), new(0, 3, 631, 579, 126, 89),
        new(0, 4, 800, 578, 126, 89), new(7, 4, 967, 577, 127, 90),
        new(7, 3, 1136, 577, 129, 90), new(7, 2, 1304, 577, 132, 89),
        new(7, 1, 1478, 577, 129, 89), new(7, 0, 1647, 577, 220, 89)
    ];

    public readonly record struct Key(int Row, int Bit, int X, int Y, int Width, int Height);
}
