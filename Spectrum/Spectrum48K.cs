using System.Numerics;
using ZXSpectrum48K.CPU;

namespace ZXSpectrum48K.Spectrum;

public sealed class Spectrum48K
{
    public const int ClockRate = 3_500_000;
    public const int FramesPerSecond = 50;
    public const int TStatesPerFrame = 69_888;
    public const int AudioSamplesPerFrame = 882;
    internal const int TStatesPerLine = 224;
    internal const int FirstScreenTState = 14_336;

    private long nextFrameEnd = TStatesPerFrame;

    public SpectrumBus Bus { get; }
    public Z80 Cpu { get; }
    
    public long FrameNumber { get; private set; }

    public Spectrum48K(ReadOnlySpan<byte> rom) : this(rom, lateUlaTiming: false) { }

    public Spectrum48K(ReadOnlySpan<byte> rom, bool lateUlaTiming)
    {
        Bus = new SpectrumBus(rom, lateUlaTiming);
        Cpu = new Z80(Bus);
        Bus.AttachClock(() => Cpu.TStates, () => Cpu.PC);
        Cpu.Reset();
    }

    public void Reset()
    {
        Cpu.Reset();
        Bus.ResetPeripherals();
        FrameNumber = 0;
        nextFrameEnd = TStatesPerFrame;
    }

    public void PowerCycle()
    {
        Bus.Tape.Eject();
        PowerCycleKeepingTape();
    }

    internal void PowerCycleKeepingTape()
    {
        Bus.ClearRam();

        // Match a fresh emulator instance while keeping the configured ROM and ULA timing.
        Cpu.AF = Cpu.SP = 0xffff;
        Cpu.BC = Cpu.DE = Cpu.HL = Cpu.IX = Cpu.IY = Cpu.WZ = 0;
        Cpu.AFShadow = Cpu.BCShadow = Cpu.DEShadow = Cpu.HLShadow = 0;
        Cpu.IntLine = Cpu.NmiLine = false;
        Reset();
    }

    public void RunFrame(Span<uint> pixels, Span<float> audio)
    {
        RunFrame(pixels, audio, render: true, fastTape: false);
    }

    internal void RunFrameWithFastTape(Span<uint> pixels, Span<float> audio)
    {
        RunFrame(pixels, audio, render: true, fastTape: true);
    }

    internal void RunFrameWithoutOutput(bool fastTape = false)
    {
        RunFrame([], [], render: false, fastTape);
    }

    private void RunFrame(Span<uint> pixels, Span<float> audio, bool render, bool fastTape)
    {
        long frameStart = nextFrameEnd - TStatesPerFrame;
        Bus.BeginFrame(frameStart, render);
        Bus.Tape.DetectLoaders = fastTape;

        while (Cpu.TStates < nextFrameEnd)
        {
            if (fastTape)
            {
                if (Bus.Tape.IsPlaying ? !render && TrySkipTapeWait() : TryFastTapeLoad())
                    continue;
            }

            Cpu.IntLine = Cpu.TStates % TStatesPerFrame < 32;
            Cpu.Step();
        }

        Cpu.IntLine = false;
        Bus.Tape.AdvanceTo(Cpu.TStates);
        if (render)
            SpectrumDisplay.Render(Bus, FrameNumber, pixels, Bus.FinishScreen());
        Bus.FillAudio(frameStart, nextFrameEnd, audio);
        FrameNumber++;
        nextFrameEnd += TStatesPerFrame;
    }

    private bool TrySkipTapeWait()
    {
        int pc = Cpu.PC;
        // Instruction fetches in screen RAM can be delayed by the ULA.
        if (pc is >= 0x3ff4 and < 0x8000 or > 0xfff3)
            return false;

        byte Op(int offset) => Bus.ReadMemory((ushort)(pc + offset));
        byte opcode = Op(0);
        if (opcode == 0x3d && Op(1) == 0x20 && Op(2) == 0xfd)
        {
            // LD-EDGE's DEC A / JR NZ delay. Execute the last DEC normally so it sets F.
            int repeats = (Cpu.A - 1) & 0xff;
            if (repeats == 0 || Cpu.TStates + repeats * 16 >= nextFrameEnd ||
                !Cpu.TryRepeatBranch(repeats * 16, repeats * 2))
                return false;
            Cpu.A = 1;
            Cpu.Step();
            return true;
        }

        if (opcode != 0x04 || Cpu.I is >= 0x40 and < 0x80 || Cpu.B == 255)
            return false;

        // INC B / RET Z / LD A,7F / IN A,(FE) / RRA. Speedlock omits the
        // ROM's RET NC (BREAK), then both use XOR C / AND 20 / JR Z back.
        if (Op(1) != 0xc8 || Op(2) != 0x3e || Op(3) != 0x7f || Op(4) != 0xdb || Op(5) != 0xfe || Op(6) != 0x1f)
            return false;
        bool checkBreak = Op(7) == 0xd0;
        int xor = checkBreak ? 8 : 7;
        if ((checkBreak && Bus.IsKeyPressed(7, 0)) ||
            Op(xor) != 0xa9 || Op(xor + 1) != 0xe6 || Op(xor + 2) != 0x20 ||
            Op(xor + 3) != 0x28 || Op(xor + 4) != (checkBreak ? 0xf3 : 0xf4))
            return false;

        long edge = Bus.Tape.NextEdge((Cpu.C & 0x20) != 0);
        long clock = Cpu.TStates;
        int count = 0;
        while (Cpu.B + count < 255 && clock + 26 < edge)
        {
            // IN starts its port cycle at T+23 and samples EAR at T+26 plus contention.
            int wait = Bus.WaitStates(Z80BusCycle.PortRead, 0x7ffe, clock + 23);
            int cycles = (checkBreak ? 59 : 54) + wait;
            if (clock + 26 + wait >= edge || clock + cycles > nextFrameEnd)
                break;
            clock += cycles;
            count++;
        }
        if (count == 0 || !Cpu.TryRepeatBranch((int)(clock - Cpu.TStates), count * (checkBreak ? 9 : 8)))
            return false;

        Cpu.B += (byte)count;
        Cpu.AF = 0x0054; // AND 20 yielded zero, setting Z, H and parity.
        return true;
    }

    private bool TryFastTapeLoad()
    {
        const ushort loadBytes = 0x0556;
        const ushort loadStart = 0x056c;
        const ushort loadReturn = 0x05e0;
        const byte carry = (byte)Z80Flags.Carry;
        if (Cpu.PC != loadStart || Bus.ReadMemory(loadBytes) != 0x14 || Bus.ReadMemory(loadBytes + 1) != 0x08 ||
            Bus.ReadMemory(loadStart) != 0xcd || Bus.ReadMemory(loadStart + 1) != 0xe7 ||
            Bus.ReadMemory(loadStart + 2) != 0x05 || Bus.ReadMemory(loadReturn) != 0xfe ||
            Bus.ReadMemory(loadReturn + 1) != 0x01 || Bus.ReadMemory(loadReturn + 2) != 0xc9 ||
            !Bus.Tape.TryTakeFastBlock(Cpu.TStates, out byte[] block))
            return false;

        byte expectedFlag = (byte)(Cpu.AFShadow >> 8);
        bool load = (Cpu.AFShadow & carry) != 0;
        ushort destination = Cpu.IX;
        ushort remaining = Cpu.DE;
        byte parity = 0;
        byte current = 0;
        byte result = expectedFlag;
        bool checksumRead = false;
        bool returnImmediately = false;

        for (int index = 0; index < block.Length; index++)
        {
            current = block[index];
            parity ^= current;

            if (index == 0)
            {
                result = (byte)(expectedFlag ^ current);
                if (result != 0)
                {
                    returnImmediately = true;
                    break;
                }
                continue;
            }

            if (remaining == 0)
            {
                result = parity;
                checksumRead = true;
                break;
            }

            if (load)
            {
                Bus.WriteMemory(destination, current);
            }
            else
            {
                result = (byte)(Bus.ReadMemory(destination) ^ current);
                if (result != 0)
                {
                    returnImmediately = true;
                    break;
                }
            }

            destination++;
            remaining--;
        }

        Cpu.IX = destination;
        Cpu.DE = remaining;
        Cpu.H = parity;
        Cpu.L = current;
        Cpu.A = result;
        if (returnImmediately)
        {
            Cpu.F = XorFlags(result);
            ReturnFromTapeRoutine();
        }
        else if (!checksumRead)
        {
            Cpu.F = (byte)Z80Flags.Zero;
            ReturnFromTapeRoutine();
        }
        else
        {
            Cpu.PC = loadReturn;
        }
        return true;
    }

    private void ReturnFromTapeRoutine()
    {
        ushort stack = Cpu.SP;
        Cpu.PC = Cpu.WZ = (ushort)(Bus.ReadMemory(stack) | Bus.ReadMemory((ushort)(stack + 1)) << 8);
        Cpu.SP += 2;
    }

    private static byte XorFlags(byte value)
    {
        int flags = value & (int)(Z80Flags.Sign | Z80Flags.X | Z80Flags.Y);
        if (value == 0)
            flags |= (int)Z80Flags.Zero;
        if ((BitOperations.PopCount(value) & 1) == 0)
            flags |= (int)Z80Flags.ParityOverflow;
        return (byte)flags;
    }
}
