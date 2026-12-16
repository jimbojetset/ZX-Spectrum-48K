using System.Buffers.Binary;
using System.Numerics;

namespace ZXSpectrum48K.Tape;

internal sealed class TapeImage(byte[] bytes)
{
    private const int TStatesPerMillisecond = 3_500;
    private readonly List<TapeBlock> blocks = [];
    private readonly List<IEnumerable<TapePulse>> blockPulses = [];
    private int offset;
    private long blockDuration;

    public static IReadOnlyList<TapeBlock> Decode(byte[] bytes, string extension)
    {
        var image = new TapeImage(bytes);
        if (extension.Equals(".tap", StringComparison.OrdinalIgnoreCase))
        {
            image.ReadTap();
        }
        else
        {
            switch (extension.ToLowerInvariant())
            {
                case ".tzx":
                    image.ReadTzx();
                    break;
                default:
                    throw new InvalidDataException("Choose a .tap or .tzx Spectrum tape file.");
            }
        }

        if (image.blocks.Count == 0)
            throw new InvalidDataException("The tape contains no playback blocks.");

        return image.blocks;
    }

    private void ReadTap()
    {
        while (offset < bytes.Length)
        {
            byte[] block = Read(Word()).ToArray();
            if (block.Length < 2)
                throw new InvalidDataException("A standard tape block needs a flag and a checksum.");
            StandardData(block, 1_000);
            FinishBlock(block);
        }
    }

    private void ReadTzx()
    {
        if (!Read(8).Span.SequenceEqual("ZXTape!\x1a"u8) || Byte() != 1)
            throw new InvalidDataException("Expected a TZX version 1 tape.");
        _ = Byte(); 

        while (offset < bytes.Length)
        {
            byte id = Byte();
            switch (id)
            {
                case 0x10:
                    {
                        int pause = Word();
                        byte[] data = Read(Word()).ToArray();
                        StandardData(data, pause);
                        FinishBlock(data, pause * TStatesPerMillisecond);
                        break;
                    }
                case 0x11:
                    {
                        int pilot = Word(), sync1 = Word(), sync2 = Word();
                        int zero = Word(), one = Word(), pilotCount = Word();
                        int lastBits = Byte(), pause = Word();
                        var data = Read(Length24());
                        Tone(pilot, pilotCount);
                        Tone(sync1, sync1 == 0 ? 0 : 1);
                        Tone(sync2, sync2 == 0 ? 0 : 1);
                        Data(data, lastBits, zero, one, pause);
                        FinishBlock();
                        break;
                    }
                case 0x12:
                    Tone(Word(), Word());
                    FinishBlock();
                    break;
                case 0x13:
                    {
                        int count = Byte();
                        var sequence = new TapePulse[count];
                        for (int i = 0; i < count; i++)
                        {
                            sequence[i] = new TapePulse(PositivePulse(Word()));
                            blockDuration += sequence[i].Duration;
                        }
                        if (count > 0)
                            blockPulses.Add(sequence);
                        FinishBlock();
                        break;
                    }
                case 0x14:
                    {
                        int zero = Word(), one = Word(), lastBits = Byte(), pause = Word();
                        Data(Read(Length24()), lastBits, zero, one, pause);
                        FinishBlock();
                        break;
                    }
                case 0x15:
                    {
                        int sampleLength = PositivePulse(Word()), pause = Word(), lastBits = Byte();
                        var data = Read(Length24());
                        ValidateData(data, lastBits);
                        blockDuration += ((data.Length - 1) * 8L + lastBits) * sampleLength;
                        blockPulses.Add(Bits(data, lastBits).Select(high => new TapePulse(sampleLength, high, false)));
                        Pause(pause);
                        FinishBlock();
                        break;
                    }
                case 0x20:
                    {
                        int pause = Word();
                        if (pause == 0)
                            blocks.Add(TapeBlock.Stop);
                        else
                        {
                            Pause(pause);
                            FinishBlock();
                        }
                        break;
                    }
                case 0x2a: // Stop on a 48K machine
                    if (Length32() != 0)
                        throw new InvalidDataException("Invalid TZX 48K stop block.");
                    blocks.Add(TapeBlock.Stop);
                    break;
                case 0x2b:
                    {
                        if (Length32() != 1)
                            throw new InvalidDataException("Invalid TZX signal level block.");
                        byte level = Byte();
                        if (level > 1)
                            throw new InvalidDataException("Invalid TZX signal level.");
                        blockPulses.Add([new TapePulse(0, level == 1, false)]);
                        FinishBlock();
                        break;
                    }
                case 0x21: // Group name
                case 0x30: // Description
                    Read(Byte());
                    break;
                case 0x22: // End of group
                    break;
                case 0x31: // Message
                    _ = Byte();
                    Read(Byte());
                    break;
                case 0x32: // Archive info
                    Read(Word());
                    break;
                case 0x33: // Hardware info
                    Read(3 * Byte());
                    break;
                case 0x35: // Custom info
                    Read(16);
                    Read(Length32());
                    break;
                case 0x5a: // Concatenated TZX header
                    Read(9);
                    break;
                default:
                    throw new InvalidDataException($"TZX block 0x{id:X2} at offset 0x{offset - 1:X} is not supported.");
            }
        }
    }

    private void StandardData(ReadOnlyMemory<byte> data, int pause)
    {
        if (data.Length < 2)
            throw new InvalidDataException("A standard tape block needs a flag and a checksum.");

        Tone(2_168, data.Span[0] < 128 ? 8_063 : 3_223);
        blockPulses.Add([new TapePulse(667), new TapePulse(735)]);
        blockDuration += 667 + 735;
        Data(data, 8, 855, 1_710, pause);
    }

    private void Tone(int duration, int count)
    {
        if (count > 0)
        {
            blockPulses.Add(Enumerable.Repeat(new TapePulse(PositivePulse(duration)), count));
            blockDuration += (long)duration * count;
        }
    }

    private void Data(ReadOnlyMemory<byte> data, int lastBits, int zero, int one, int pause)
    {
        ValidateData(data, lastBits);
        blockPulses.Add(DataPulses(data, lastBits,
            new TapePulse(PositivePulse(zero)), new TapePulse(PositivePulse(one))));
        // Each bit occupies two pulses. Count the ones without expanding the whole tape.
        ReadOnlySpan<byte> bytes = data.Span;
        int ones = BitOperations.PopCount((uint)bytes[^1] >> (8 - lastBits));
        foreach (byte value in bytes[..^1])
            ones += BitOperations.PopCount(value);
        int zeros = (bytes.Length - 1) * 8 + lastBits - ones;
        blockDuration += 2L * (zeros * (long)zero + ones * (long)one);
        Pause(pause);
    }

    private void Pause(int milliseconds)
    {
        if (milliseconds == 0)
            return;

        blockDuration += milliseconds * TStatesPerMillisecond;
        blockPulses.Add([
            new TapePulse(TStatesPerMillisecond, ToggleAtEnd: false),
            new TapePulse((milliseconds - 1) * TStatesPerMillisecond, false, false)
        ]);
    }

    private void FinishBlock(byte[]? standardData = null, int trailingPause = 0)
    {
        if (blockPulses.Count == 0)
            return;

        IEnumerable<TapePulse>[] pulses = [.. blockPulses];
        blocks.Add(new TapeBlock(pulses.SelectMany(section => section), blockDuration, standardData, trailingPause));
        blockDuration = 0;
        blockPulses.Clear();
    }

    private static IEnumerable<TapePulse> DataPulses(ReadOnlyMemory<byte> data, int lastBits, TapePulse zero, TapePulse one)
    {
        foreach (bool bit in Bits(data, lastBits))
        {
            TapePulse pulse = bit ? one : zero;
            yield return pulse;
            yield return pulse;
        }
    }

    private static IEnumerable<bool> Bits(ReadOnlyMemory<byte> data, int lastBits)
    {
        for (int index = 0; index < data.Length; index++)
        {
            int value = data.Span[index];
            int bits = index == data.Length - 1 ? lastBits : 8;
            for (int bit = 0; bit < bits; bit++)
                yield return (value & (0x80 >> bit)) != 0;
        }
    }

    private static void ValidateData(ReadOnlyMemory<byte> data, int lastBits)
    {
        if (data.IsEmpty || lastBits is < 1 or > 8)
            throw new InvalidDataException("Invalid tape data block or final byte bit count.");
    }

    private static int PositivePulse(int duration) =>
        duration > 0 ? duration : throw new InvalidDataException("Tape pulse length must be positive.");

    private byte Byte() => Read(1).Span[0];
    private int Word() => BinaryPrimitives.ReadUInt16LittleEndian(Read(2).Span);
    private int Length24() => Byte() | (Byte() << 8) | (Byte() << 16);

    private int Length32()
    {
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(Read(4).Span);
        return length <= int.MaxValue ? (int)length : throw new InvalidDataException("Tape block is too large.");
    }

    private ReadOnlyMemory<byte> Read(int length)
    {
        if (length > bytes.Length - offset)
            throw new InvalidDataException($"The tape ends inside a block at offset 0x{offset:X}.");

        var data = bytes.AsMemory(offset, length);
        offset += length;
        return data;
    }
}

internal sealed record TapeBlock(IEnumerable<TapePulse> Pulses, long Duration, byte[]? StandardData, int TrailingPause = 0)
{
    public static readonly TapeBlock Stop = new([TapePulse.Stop], 0, null);
}
