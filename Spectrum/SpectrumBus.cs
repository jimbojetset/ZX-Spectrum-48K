using ZXSpectrum48K.CPU;
using ZXSpectrum48K.Tape;

namespace ZXSpectrum48K.Spectrum;

public enum SpectrumJoystick
{
    None,
    Kempston,
    Sinclair1,
    Sinclair2
}

public sealed class SpectrumBus : IZ80Bus
{
    private const int RomSize = 0x4000;
    private const int FirstUlaFetch = Spectrum48K.FirstScreenTState + 2;
    private const int FetchesPerLine = 64;
    private static readonly UlaFetch[] UlaFetches = BuildUlaFetches();
    private static readonly int[] Contention = [6, 5, 4, 3, 2, 1, 0, 0];
    private static readonly float[] BeeperAmplitudes = [-0.12f, -0.097f, 0.110f, 0.12f];
    private const float SpeakerDcDecay = 0.975f;
    // The Spectrum's small speaker rolls off the harsh upper harmonics of the ULA's one-bit output.
    private const float SpeakerLowPassResponse = 0.45f;
    private readonly Memory memory = new();
    private readonly int ulaDelay;
    private readonly byte[] screenBytes = new byte[UlaFetches.Length];
    private readonly byte[] keyboardRows = new byte[8];
    private readonly List<BorderChange> borderChanges = [];
    private readonly List<BeeperChange> beeperChanges = [];
    private Func<long> clock = static () => 0;
    private Func<ushort> programCounter = static () => 0;
    private int beeperLevel;
    private int beeperFrameLevel;
    private byte joystickState;
    private long screenFrameStart;
    private int nextUlaFetch;
    private bool captureScreen;
    private float previousSpeakerAmplitude = BeeperAmplitudes[0];
    private float speakerOutput;
    private float filteredSpeakerOutput;

    public byte BorderColour { get; private set; }
    internal byte FrameStartBorderColour { get; private set; }
    internal IReadOnlyList<BorderChange> BorderChanges => borderChanges;
    public bool EarInput { get; set; }
    public TapeDeck Tape { get; } = new();
    public SpectrumJoystick Joystick { get; set; }

    public SpectrumBus(ReadOnlySpan<byte> romImage) : this(romImage, lateUlaTiming: false) { }

    internal SpectrumBus(ReadOnlySpan<byte> romImage, bool lateUlaTiming)
    {
        if (romImage.Length != RomSize)
            throw new ArgumentException("A ZX Spectrum 48K ROM must be exactly 16 KiB.", nameof(romImage));

        ulaDelay = lateUlaTiming ? 1 : 0;
        memory.Load(romImage);
        Array.Fill(keyboardRows, (byte)0x1f);
    }

    public void AttachClock(Func<long> readTStates, Func<ushort>? readProgramCounter = null)
    {
        clock = readTStates ?? throw new ArgumentNullException(nameof(readTStates));
        programCounter = readProgramCounter ?? (static () => 0);
    }

    public byte ReadMemory(ushort address) => memory[address];

    internal void ClearRam() => memory.ClearFrom(RomSize);

    public void WriteMemory(ushort address, byte value)
    {
        if (address < RomSize)
            return;

        // The ULA keeps bytes it fetched before the Z80 finished writing to screen RAM.
        if (address < 0x5b00 && captureScreen && nextUlaFetch < UlaFetches.Length)
            FetchScreenBefore(clock() - screenFrameStart);
        memory[address] = value;
    }

    public byte ReadPort(ushort address)
    {
        if (Joystick == SpectrumJoystick.Kempston && (address & 0x00e0) == 0)
            return joystickState;

        if ((address & 1) != 0)
            return ReadFloatingBus(clock());

        byte keys = 0x1f;
        for (int row = 0; row < keyboardRows.Length; row++)
        {
            if ((address & (1 << (row + 8))) == 0)
            {
                keys &= keyboardRows[row];
                keys &= ReadSinclairJoystickRow(row);
            }
        }

        bool earHigh = Tape.ReadEar(clock(), programCounter(), EarInput);
        return (byte)(keys | (earHigh ? 0xe0 : 0xa0));
    }

    public void WritePort(ushort address, byte value)
    {
        if ((address & 1) != 0)
            return;

        byte colour = (byte)(value & 7);
        if (colour != BorderColour)
        {
            BorderColour = colour;
            long ioEnd = clock() + 4 - ulaDelay;
            borderChanges.Add(new BorderChange((ioEnd - 3) & ~3L, colour));
        }

        int level = (value >> 3) & 3;
        if (level != beeperLevel)
        {
            beeperLevel = level;
            beeperChanges.Add(new BeeperChange(clock(), level));
        }
    }

    public int WaitStates(Z80BusCycle cycle, ushort address, long tState)
    {
        bool contendedMemory = cycle is Z80BusCycle.OpcodeFetch or Z80BusCycle.MemoryRead or Z80BusCycle.MemoryWrite or Z80BusCycle.Internal
            && address is >= 0x4000 and < 0x8000;
        if (contendedMemory)
            return ContentionDelay(tState);

        return cycle is Z80BusCycle.PortRead or Z80BusCycle.PortWrite
            ? PortContentionDelay(address, tState)
            : 0;
    }

    public void SetKey(int row, int bit, bool pressed)
    {
        if ((uint)row >= 8 || (uint)bit >= 5)
            throw new ArgumentOutOfRangeException((uint)row >= 8 ? nameof(row) : nameof(bit));

        byte mask = (byte)(1 << bit);
        if (pressed)
            keyboardRows[row] &= (byte)~mask;
        else
            keyboardRows[row] |= mask;
    }

    public void ReleaseKeyboard() => Array.Fill(keyboardRows, (byte)0x1f);

    internal bool IsKeyPressed(int row, int bit) =>
        ((keyboardRows[row] & ReadSinclairJoystickRow(row)) & (1 << bit)) == 0;

    public void SetJoystick(bool left, bool right, bool up, bool down, bool fire)
    {
        joystickState = 0;
        if (right)
            joystickState |= 0x01;
        if (left)
            joystickState |= 0x02;
        if (down)
            joystickState |= 0x04;
        if (up)
            joystickState |= 0x08;
        if (fire)
            joystickState |= 0x10;
    }

    public void ReleaseJoystick() => joystickState = 0;

    public void ResetPeripherals()
    {
        BorderColour = FrameStartBorderColour = 0;
        borderChanges.Clear();
        captureScreen = false;
        EarInput = false;
        Tape.Reset();
        beeperLevel = beeperFrameLevel = 0;
        previousSpeakerAmplitude = BeeperAmplitudes[0];
        speakerOutput = filteredSpeakerOutput = 0;
        beeperChanges.Clear();
        ReleaseKeyboard();
        ReleaseJoystick();
    }

    internal void BeginFrame(long frameStart, bool render)
    {
        screenFrameStart = frameStart;
        nextUlaFetch = 0;
        captureScreen = render;

        int change = 0;
        while (change < borderChanges.Count && borderChanges[change].TState < frameStart)
            FrameStartBorderColour = borderChanges[change++].Colour;

        if (change > 0)
            borderChanges.RemoveRange(0, change);
    }

    internal ReadOnlySpan<byte> FinishScreen()
    {
        FetchScreenBefore(Spectrum48K.TStatesPerFrame);
        captureScreen = false;
        return screenBytes;
    }

    private void FetchScreenBefore(long tState)
    {
        while (nextUlaFetch < UlaFetches.Length && UlaFetches[nextUlaFetch].TState + ulaDelay < tState)
        {
            screenBytes[nextUlaFetch] = memory[UlaFetches[nextUlaFetch].Address];
            nextUlaFetch++;
        }
    }

    private byte ReadFloatingBus(long tState)
    {
        int elapsed = (int)(tState % Spectrum48K.TStatesPerFrame) - FirstUlaFetch - ulaDelay;
        if (elapsed < 0)
            return 0xff;

        int row = elapsed / Spectrum48K.TStatesPerLine;
        int cycle = elapsed % Spectrum48K.TStatesPerLine;
        if (row >= 192 || cycle >= 128 || (cycle & 4) != 0)
            return 0xff;

        int fetch = row * FetchesPerLine + (cycle >> 3) * 4 + (cycle & 3);
        return memory[UlaFetches[fetch].Address];
    }

    private static UlaFetch[] BuildUlaFetches()
    {
        var fetches = new UlaFetch[192 * FetchesPerLine];
        for (int row = 0; row < 192; row++)
        for (int column = 0; column < 32; column++)
        {
            // Two bitmap/attribute pairs share an eight-T-state DRAM window.
            int tState = FirstUlaFetch + row * Spectrum48K.TStatesPerLine + (column / 2) * 8 + (column & 1) * 2;
            int index = row * FetchesPerLine + column * 2;
            fetches[index] = new UlaFetch(tState, (ushort)(SpectrumDisplay.BitmapAddress(row) + column));
            fetches[index + 1] = new UlaFetch(tState + 1, (ushort)(SpectrumDisplay.AttributeAddress(row) + column));
        }
        return fetches;
    }

    public void FillAudio(long frameStart, long frameEnd, Span<float> samples)
    {
        Tape.FillMonitorAudio(frameStart, frameEnd, samples);
        int change = 0;
        while (change < beeperChanges.Count && beeperChanges[change].TState < frameStart)
            beeperFrameLevel = beeperChanges[change++].Level;

        for (int sample = 0; sample < samples.Length; sample++)
        {
            long sampleStart = frameStart + (long)sample * (frameEnd - frameStart) / samples.Length;
            long sampleEnd = frameStart + (long)(sample + 1) * (frameEnd - frameStart) / samples.Length;
            long position = sampleStart;
            float beeperAmplitude = 0;

            while (change < beeperChanges.Count && beeperChanges[change].TState < sampleEnd)
            {
                BeeperChange edge = beeperChanges[change++];
                long edgeTime = Math.Max(sampleStart, edge.TState);
                beeperAmplitude += BeeperAmplitudes[beeperFrameLevel] * (edgeTime - position);
                position = edgeTime;
                beeperFrameLevel = edge.Level;
            }

            beeperAmplitude += BeeperAmplitudes[beeperFrameLevel] * (sampleEnd - position);
            beeperAmplitude /= sampleEnd - sampleStart;

            float amplitude = beeperAmplitude + samples[sample];
            speakerOutput = amplitude - previousSpeakerAmplitude + SpeakerDcDecay * speakerOutput;
            previousSpeakerAmplitude = amplitude;
            if (MathF.Abs(speakerOutput) < 0.000001f)
                speakerOutput = 0;

            filteredSpeakerOutput += SpeakerLowPassResponse * (speakerOutput - filteredSpeakerOutput);
            if (MathF.Abs(filteredSpeakerOutput) < 0.000001f)
                filteredSpeakerOutput = 0;
            samples[sample] = filteredSpeakerOutput;
        }

        while (change < beeperChanges.Count && beeperChanges[change].TState < frameEnd)
            beeperFrameLevel = beeperChanges[change++].Level;

        if (samples.IsEmpty)
        {
            previousSpeakerAmplitude = BeeperAmplitudes[beeperFrameLevel] + Tape.MonitorFrameAmplitude;
            speakerOutput = filteredSpeakerOutput = 0;
        }

        if (change > 0)
            beeperChanges.RemoveRange(0, change);
    }

    private int ContentionDelay(long tState)
    {
        int displayTState = (int)(tState % Spectrum48K.TStatesPerFrame) - (Spectrum48K.FirstScreenTState - 1) - ulaDelay;
        if (displayTState < 0)
            return 0;

        int line = displayTState / Spectrum48K.TStatesPerLine;
        int position = displayTState % Spectrum48K.TStatesPerLine;
        return line < 192 && position < 128 ? Contention[position & 7] : 0;
    }

    private int PortContentionDelay(ushort address, long tState)
    {
        bool contendedAddress = address is >= 0x4000 and < 0x8000;
        bool ulaPort = (address & 1) == 0;
        if (!contendedAddress)
            return ulaPort ? ContentionDelay(tState + 1) : 0;

        int delay = ContentionDelay(tState);
        tState += delay + 1;
        if (ulaPort)
            return delay + ContentionDelay(tState);

        for (int phase = 1; phase < 4; phase++)
        {
            int phaseDelay = ContentionDelay(tState);
            delay += phaseDelay;
            tState += phaseDelay + 1;
        }
        return delay;
    }

    private byte ReadSinclairJoystickRow(int row)
    {
        bool sinclair1 = Joystick == SpectrumJoystick.Sinclair1;
        bool selected = Joystick switch
        {
            SpectrumJoystick.Sinclair1 => row == 4,
            SpectrumJoystick.Sinclair2 => row == 3,
            _ => false
        };
        if (!selected)
            return 0x1f;

        byte keys = 0x1f;
        if ((joystickState & 0x02) != 0)
            keys = (byte)(keys & ~(1 << (sinclair1 ? 4 : 0)));
        if ((joystickState & 0x01) != 0)
            keys = (byte)(keys & ~(1 << (sinclair1 ? 3 : 1)));
        if ((joystickState & 0x04) != 0)
            keys = (byte)(keys & ~(1 << 2));
        if ((joystickState & 0x08) != 0)
            keys = (byte)(keys & ~(1 << (sinclair1 ? 1 : 3)));
        if ((joystickState & 0x10) != 0)
            keys = (byte)(keys & ~(1 << (sinclair1 ? 0 : 4)));
        return keys;
    }

    internal readonly record struct BorderChange(long TState, byte Colour);
    private readonly record struct BeeperChange(long TState, int Level);
    private readonly record struct UlaFetch(int TState, ushort Address);
}
