using System.Numerics;

namespace ZXSpectrum48K.CPU;

public enum Z80BusCycle
{
    OpcodeFetch,
    MemoryRead,
    MemoryWrite,
    PortRead,
    PortWrite,
    InterruptAcknowledge,
    Internal,
    NmiAcknowledge
}

public interface IZ80Bus
{
    byte ReadMemory(ushort address);
    void WriteMemory(ushort address, byte value);
    byte ReadPort(ushort address) => 0xff;
    void WritePort(ushort address, byte value) { }
    byte AcknowledgeInterrupt(ushort pc) => 0xff;
    byte ReadInterruptOperand(ushort pc) => ReadMemory(pc);
    void Refresh(ushort address, long tState) { }
    void ReturnFromInterrupt() { }
    int WaitStates(Z80BusCycle cycle, ushort address, long tState) => 0;
}

public enum Z80InterruptMode : byte
{
    Mode0,
    Mode1,
    Mode2
}

[Flags]
public enum Z80Flags : byte
{
    Carry = 0x01,
    Subtract = 0x02,
    ParityOverflow = 0x04,
    X = 0x08,
    HalfCarry = 0x10,
    Y = 0x20,
    Zero = 0x40,
    Sign = 0x80
}

public sealed class Z80(IZ80Bus memory)
{
    private const int Carry = (int)Z80Flags.Carry;
    private const int Subtract = (int)Z80Flags.Subtract;
    private const int ParityOverflow = (int)Z80Flags.ParityOverflow;
    private const int HalfCarry = (int)Z80Flags.HalfCarry;
    private const int Zero = (int)Z80Flags.Zero;
    private const int Sign = (int)Z80Flags.Sign;
    private const int XY = (int)(Z80Flags.X | Z80Flags.Y);

    private enum Index { None, IX, IY }

    private bool nmiLine;
    private bool nmiPending;
    private bool acceptingNmi;
    private bool interruptInstruction;
    private bool flagsWritten;

    public IZ80Bus Memory { get; } = memory ?? throw new ArgumentNullException(nameof(memory));
    public byte A { get; set; } = 0xff;
    public byte F { get; set; } = 0xff;
    public byte B { get; set; }
    public byte C { get; set; }
    public byte D { get; set; }
    public byte E { get; set; }
    public byte H { get; set; }
    public byte L { get; set; }
    public ushort AFShadow { get; set; }
    public ushort BCShadow { get; set; }
    public ushort DEShadow { get; set; }
    public ushort HLShadow { get; set; }
    public ushort IX { get; set; }
    public ushort IY { get; set; }
    public ushort SP { get; set; } = 0xffff;
    public ushort PC { get; set; }
    public byte I { get; set; }
    public byte R { get; set; }
    public ushort WZ { get; set; }
    public byte Q { get; set; }
    public bool IFF1 { get; set; }
    public bool IFF2 { get; set; }
    public Z80InterruptMode InterruptMode { get; set; }
    public bool Halted { get; private set; }
    public bool IntLine { get; set; }
    public bool InterruptInhibited { get; private set; }
    public bool LoadedAFromIR { get; private set; }
    public long TStates { get; private set; }

    public bool NmiLine
    {
        get => nmiLine;
        set
        {
            if (value && !nmiLine && !acceptingNmi)
                nmiPending = true;
            nmiLine = value;
        }
    }

    public ushort AF { get => Word(A, F); set { A = High(value); F = Low(value); } }
    public ushort BC { get => Word(B, C); set { B = High(value); C = Low(value); } }
    public ushort DE { get => Word(D, E); set { D = High(value); E = Low(value); } }
    public ushort HL { get => Word(H, L); set { H = High(value); L = Low(value); } }

    public void Reset()
    {
        PC = 0;
        I = R = Q = 0;
        IFF1 = IFF2 = false;
        InterruptMode = Z80InterruptMode.Mode0;
        Halted = InterruptInhibited = LoadedAFromIR = false;
        nmiPending = acceptingNmi = interruptInstruction = flagsWritten = false;
        TStates = 0;
    }

    public int Step()
    {
        long start = TStates;
        bool inhibitInt = InterruptInhibited;
        bool loadedAFromIR = LoadedAFromIR;
        InterruptInhibited = LoadedAFromIR = flagsWritten = false;

        if (nmiPending)
        {
            AcceptNmi();
        }
        else if (IntLine && IFF1 && !inhibitInt)
        {
            if (loadedAFromIR)
                Q = F = (byte)(F & ~ParityOverflow);
            AcceptInterrupt();
        }
        else if (Halted)
        {
            FetchOpcode(advance: false);
        }
        else
        {
            Execute(FetchOpcode());
        }

        Q = flagsWritten ? F : (byte)0;
        return (int)(TStates - start);
    }

    private void AcceptNmi()
    {
        nmiPending = false;
        acceptingNmi = true;
        IFF1 = Halted = false;
        try
        {
            BeginCycle(Z80BusCycle.NmiAcknowledge, PC);
            _ = Memory.ReadMemory(PC);
            EndM1(4);
            Tick(1);
            Push(PC);
            PC = WZ = 0x0066;
        }
        finally
        {
            acceptingNmi = false;
        }
    }

    private void AcceptInterrupt()
    {
        Halted = IFF1 = IFF2 = false;
        byte vector = InterruptByte();
        switch (InterruptMode)
        {
            case Z80InterruptMode.Mode0:
                interruptInstruction = true;
                try
                {
                    Execute(vector);
                }
                finally
                {
                    interruptInstruction = false;
                }
                break;
            case Z80InterruptMode.Mode1:
                Tick(1);
                Push(PC);
                PC = WZ = 0x0038;
                break;
            case Z80InterruptMode.Mode2:
                Tick(1);
                Push(PC);
                PC = WZ = ReadWord(Word(I, vector));
                break;
        }
    }

    private void Execute(byte opcode)
    {
        Index index = Index.None;
        while (opcode is 0xdd or 0xfd)
        {
            Q = 0;
            index = opcode == 0xdd ? Index.IX : Index.IY;
            opcode = FetchOpcode();
        }

        switch (opcode)
        {
            case 0xcb when index != Index.None:
                ushort address = IndexedAddress(index);
                ushort opcodeAddress = PC;
                byte operation = FetchByte();
                InternalCycles(opcodeAddress, 2);
                ExecuteCB(operation, address, indexed: true);
                break;
            case 0xcb:
                ExecuteCB(FetchOpcode(), HL, indexed: false);
                break;
            case 0xed:
                ExecuteED(FetchOpcode());
                break;
            default:
                ExecuteBase(opcode, index);
                break;
        }
    }

    private void ExecuteBase(byte opcode, Index index)
    {
        int x = opcode >> 6;
        int y = (opcode >> 3) & 7;
        int z = opcode & 7;
        int pair = y >> 1;

        switch (x)
        {
            case 0:
                switch (z)
                {
                    case 0:
                        switch (y)
                        {
                            case 0: break;
                            case 1: (AF, AFShadow) = (AFShadow, AF); break;
                            case 2:
                                InternalCycles(RefreshAddress, 1);
                                B--;
                                RelativeJump(B != 0);
                                break;
                            case 3: RelativeJump(true); break;
                            default: RelativeJump(Condition(y - 4)); break;
                        }
                        break;
                    case 1:
                        if ((y & 1) == 0)
                            SetPair(pair, index, FetchWord());
                        else
                            AddPair(index, GetPair(pair, index));
                        break;
                    case 2:
                        LoadIndirect(y, index);
                        break;
                    case 3:
                        InternalCycles(RefreshAddress, 2);
                        SetPair(pair, index, (ushort)(GetPair(pair, index) + ((y & 1) == 0 ? 1 : -1)));
                        break;
                    case 4:
                    case 5:
                        if (y == 6)
                        {
                            ushort address = OperandAddress(index);
                            byte value = Read(address);
                            InternalCycles(address, 1);
                            Write(address, IncDec(value, z == 5));
                        }
                        else
                        {
                            SetRegister(y, index, IncDec(GetRegister(y, index), z == 5));
                        }
                        break;
                    case 6:
                        if (y != 6)
                            SetRegister(y, index, FetchByte());
                        else if (index == Index.None)
                            Write(HL, FetchByte());
                        else
                        {
                            ushort address = IndexedAddress(index);
                            ushort immediateAddress = PC;
                            byte value = FetchByte();
                            InternalCycles(immediateAddress, 2);
                            Write(address, value);
                        }
                        break;
                    case 7:
                        AccumulatorOperation(y);
                        break;
                }
                break;
            case 1:
                if (y == 6 && z == 6)
                    Halted = true;
                else if (y == 6)
                    Write(OperandAddress(index), GetRegister(z, Index.None));
                else if (z == 6)
                    SetRegister(y, Index.None, Read(OperandAddress(index)));
                else
                    SetRegister(y, index, GetRegister(z, index));
                break;
            case 2:
                Alu(y, z == 6 ? Read(OperandAddress(index)) : GetRegister(z, index));
                break;
            case 3:
                switch (z)
                {
                    case 0:
                        InternalCycles(RefreshAddress, 1);
                        if (Condition(y))
                            PC = WZ = Pop();
                        break;
                    case 1:
                        if ((y & 1) == 0)
                        {
                            if (pair == 3)
                                AF = Pop();
                            else
                                SetPair(pair, index, Pop());
                        }
                        else
                        {
                            switch (pair)
                            {
                                case 0: PC = WZ = Pop(); break;
                                case 1:
                                    (BC, BCShadow) = (BCShadow, BC);
                                    (DE, DEShadow) = (DEShadow, DE);
                                    (HL, HLShadow) = (HLShadow, HL);
                                    break;
                                case 2: PC = GetPair(2, index); break;
                                case 3:
                                    InternalCycles(RefreshAddress, 2);
                                    SP = GetPair(2, index);
                                    break;
                            }
                        }
                        break;
                    case 2:
                        WZ = FetchWord();
                        if (Condition(y))
                            PC = WZ;
                        break;
                    case 3:
                        Miscellaneous(y, index);
                        break;
                    case 4:
                        Call(Condition(y));
                        break;
                    case 5:
                        if ((y & 1) == 0)
                        {
                            InternalCycles(RefreshAddress, 1);
                            Push(pair == 3 ? AF : GetPair(pair, index));
                        }
                        else
                            Call(true);
                        break;
                    case 6:
                        Alu(y, FetchByte());
                        break;
                    case 7:
                        InternalCycles(RefreshAddress, 1);
                        Push(PC);
                        PC = WZ = (ushort)(y * 8);
                        break;
                }
                break;
        }
    }

    private void LoadIndirect(int operation, Index index)
    {
        ushort address = (operation >> 1) switch
        {
            0 => BC,
            1 => DE,
            _ => FetchWord()
        };
        WZ = (ushort)(address + 1);
        switch (operation)
        {
            case 0 or 2 or 6:
                WZ = Word(A, Low(WZ));
                Write(address, A);
                break;
            case 1 or 3 or 7:
                A = Read(address);
                break;
            case 4:
                WriteWord(address, GetPair(2, index));
                break;
            case 5:
                SetPair(2, index, ReadWord(address));
                break;
        }
    }

    private void Miscellaneous(int operation, Index index)
    {
        switch (operation)
        {
            case 0:
                PC = WZ = FetchWord();
                break;
            case 2:
                ushort output = Word(A, FetchByte());
                WZ = Word(A, (byte)(output + 1));
                Out(output, A);
                break;
            case 3:
                ushort input = Word(A, FetchByte());
                WZ = (ushort)(input + 1);
                A = In(input);
                break;
            case 4:
                ushort value = ReadWord(SP);
                ushort old = GetPair(2, index);
                InternalCycles((ushort)(SP + 1), 1);
                Write((ushort)(SP + 1), High(old));
                Write(SP, Low(old));
                InternalCycles(SP, 2);
                SetPair(2, index, WZ = value);
                break;
            case 5:
                (DE, HL) = (HL, DE);
                break;
            case 6:
                IFF1 = IFF2 = false;
                break;
            case 7:
                IFF1 = IFF2 = InterruptInhibited = true;
                break;
        }
    }

    private void ExecuteCB(byte opcode, ushort address, bool indexed)
    {
        int operation = opcode >> 6;
        int bit = (opcode >> 3) & 7;
        int register = opcode & 7;
        bool fromMemory = indexed || register == 6;
        byte value = fromMemory ? Read(address) : GetRegister(register, Index.None);
        if (fromMemory)
            InternalCycles(address, 1);

        if (operation == 1)
        {
            int tested = value & (1 << bit);
            int xy = fromMemory ? High(WZ) : value;
            SetFlags((F & Carry) | HalfCarry | (xy & XY) | (tested & Sign) |
                (tested == 0 ? Zero | ParityOverflow : 0));
            return;
        }

        byte result = operation switch
        {
            0 => Rotate(bit, value, accumulatorOnly: false),
            2 => (byte)(value & ~(1 << bit)),
            _ => (byte)(value | (1 << bit))
        };
        if (fromMemory)
            Write(address, result);
        if (register != 6)
            SetRegister(register, Index.None, result);
    }

    private void ExecuteED(byte opcode)
    {
        int x = opcode >> 6;
        int y = (opcode >> 3) & 7;
        int z = opcode & 7;

        if (x == 2 && y >= 4 && z <= 3)
        {
            int direction = (y & 1) == 0 ? 1 : -1;
            bool repeat = y >= 6;
            switch (z)
            {
                case 0: BlockTransfer(direction, repeat); break;
                case 1: BlockCompare(direction, repeat); break;
                default: BlockIo(direction, repeat, input: z == 2); break;
            }
            return;
        }

        if (x != 1)
            return;

        switch (z)
        {
            case 0:
                WZ = (ushort)(BC + 1);
                byte value = In(BC);
                if (y != 6)
                    SetRegister(y, Index.None, value);
                SetFlags((F & Carry) | SignZeroXY(value) | Parity(value));
                break;
            case 1:
                WZ = (ushort)(BC + 1);
                Out(BC, y == 6 ? (byte)0 : GetRegister(y, Index.None));
                break;
            case 2:
                AddSubtractHL(GetPair(y >> 1, Index.None), subtract: (y & 1) == 0);
                break;
            case 3:
                ushort address = FetchWord();
                WZ = (ushort)(address + 1);
                if ((y & 1) == 0)
                    WriteWord(address, GetPair(y >> 1, Index.None));
                else
                    SetPair(y >> 1, Index.None, ReadWord(address));
                break;
            case 4:
                byte oldA = A;
                A = 0;
                Alu(2, oldA);
                break;
            case 5:
                if (opcode == 0x4d)
                    Memory.ReturnFromInterrupt();
                PC = WZ = Pop();
                InterruptInhibited = IFF1 != IFF2;
                IFF1 = IFF2;
                break;
            case 6:
                InterruptMode = (y & 3) switch
                {
                    2 => Z80InterruptMode.Mode1,
                    3 => Z80InterruptMode.Mode2,
                    _ => Z80InterruptMode.Mode0
                };
                break;
            case 7:
                switch (y)
                {
                    case 0: InternalCycles(RefreshAddress, 1); I = A; break;
                    case 1: InternalCycles(RefreshAddress, 1); R = A; break;
                    case 2:
                    case 3:
                        InternalCycles(RefreshAddress, 1);
                        A = y == 2 ? I : R;
                        SetFlags((F & Carry) | SignZeroXY(A) | (IFF2 ? ParityOverflow : 0));
                        LoadedAFromIR = true;
                        break;
                    case 4:
                    case 5:
                        RotateNibbles(left: y == 5);
                        break;
                }
                break;
        }
    }

    private void RotateNibbles(bool left)
    {
        byte value = Read(HL);
        InternalCycles(HL, 4);
        byte result = left ? (byte)((value << 4) | (A & 15)) : (byte)((A << 4) | (value >> 4));
        A = (byte)((A & 0xf0) | (left ? value >> 4 : value & 15));
        Write(HL, result);
        WZ = (ushort)(HL + 1);
        SetFlags((F & Carry) | SignZeroXY(A) | Parity(A));
    }

    private void BlockTransfer(int direction, bool repeat)
    {
        byte value = Read(HL);
        ushort destination = DE;
        Write(destination, value);
        InternalCycles(destination, 2);
        HL = (ushort)(HL + direction);
        DE = (ushort)(DE + direction);
        BC--;
        int flags = (F & (Sign | Zero | Carry)) | (BC != 0 ? ParityOverflow : 0);
        int xy = repeat && BC != 0 ? RepeatBlock(destination) : BlockXY(A + value);
        SetFlags(flags | xy);
    }

    private void BlockCompare(int direction, bool repeat)
    {
        ushort source = HL;
        byte value = Read(source);
        InternalCycles(source, 5);
        HL = (ushort)(HL + direction);
        BC--;
        byte result = (byte)(A - value);
        int half = (A ^ value ^ result) & HalfCarry;
        int flags = (F & Carry) | Subtract | half | SignZero(result) |
            (BC != 0 ? ParityOverflow : 0);
        if (repeat && BC != 0 && result != 0)
            SetFlags(flags | RepeatBlock(source));
        else
        {
            WZ = (ushort)(WZ + direction);
            SetFlags(flags | BlockXY(result - (half >> 4)));
        }
    }

    private void BlockIo(int direction, bool repeat, bool input)
    {
        InternalCycles(RefreshAddress, 1);
        ushort address = HL;
        byte value;
        int sum;
        if (input)
        {
            WZ = (ushort)(BC + direction);
            value = In(BC);
            Write(HL, value);
            HL = (ushort)(HL + direction);
            B--;
            sum = value + (byte)(C + direction);
        }
        else
        {
            value = Read(HL);
            HL = (ushort)(HL + direction);
            B--;
            WZ = (ushort)(BC + direction);
            Out(BC, value);
            sum = value + L;
        }

        bool carry = sum > 0xff;
        bool subtract = (value & 0x80) != 0;
        int flags = SignZero(B) | (subtract ? Subtract : 0) | (carry ? Carry : 0);
        int parity = (sum & 7) ^ B;
        if (repeat && B != 0)
        {
            flags |= RepeatBlock(input ? address : BC);
            if (carry)
            {
                int adjustedB = B + (subtract ? -1 : 1);
                parity ^= adjustedB & 7;
                if (subtract ? (B & 15) == 0 : (B & 15) == 15)
                    flags |= HalfCarry;
            }
            else
            {
                parity ^= B & 7;
            }
        }
        else
        {
            flags |= (B & XY) | (carry ? HalfCarry : 0);
        }
        SetFlags(flags | Parity(parity));
    }

    private int RepeatBlock(ushort address)
    {
        InternalCycles(address, 5);
        PC = (ushort)(PC - 2);
        WZ = (ushort)(PC + 1);
        return High(PC) & XY;
    }

    private static int BlockXY(int value) => (value & 8) | ((value & 2) << 4);

    private void SetFlags(int value)
    {
        F = (byte)value;
        flagsWritten = true;
    }

    private static int SignZero(byte value) => (value & Sign) | (value == 0 ? Zero : 0);
    private static int SignZeroXY(byte value) => SignZero(value) | (value & XY);
    private static int Parity(int value) => (BitOperations.PopCount((byte)value) & 1) == 0 ? ParityOverflow : 0;

    private byte IncDec(byte value, bool decrement)
    {
        byte result = (byte)(value + (decrement ? -1 : 1));
        SetFlags((F & Carry) | SignZeroXY(result) | ((value ^ result) & HalfCarry) |
            (value == (decrement ? 0x80 : 0x7f) ? ParityOverflow : 0) |
            (decrement ? Subtract : 0));
        return result;
    }

    private void Alu(int operation, byte operand)
    {
        switch (operation)
        {
            case 4: A &= operand; break;
            case 5: A ^= operand; break;
            case 6: A |= operand; break;
            default:
                bool subtract = operation is 2 or 3 or 7;
                int carry = (operation is 1 or 3) ? F & Carry : 0;
                int result = subtract ? A - operand - carry : A + operand + carry;
                byte value = (byte)result;
                int overflow = (A ^ value) & (subtract ? A ^ operand : ~(A ^ operand));
                SetFlags(SignZero(value) | ((operation == 7 ? operand : value) & XY) |
                    ((A ^ operand ^ value) & HalfCarry) | ((overflow & 0x80) >> 5) |
                    (subtract ? Subtract : 0) | ((result >> 8) & Carry));
                if (operation != 7)
                    A = value;
                return;
        }
        SetFlags(SignZeroXY(A) | Parity(A) | (operation == 4 ? HalfCarry : 0));
    }

    private void AddPair(Index index, ushort operand)
    {
        ushort lhs = GetPair(2, index);
        int result = lhs + operand;
        WZ = (ushort)(lhs + 1);
        InternalCycles(RefreshAddress, 7);
        SetPair(2, index, (ushort)result);
        SetFlags((F & (Sign | Zero | ParityOverflow)) | ((result >> 8) & XY) |
            (((lhs ^ operand ^ result) >> 8) & HalfCarry) | (result >> 16));
    }

    private void AddSubtractHL(ushort operand, bool subtract)
    {
        ushort lhs = HL;
        int carry = F & Carry;
        int result = subtract ? lhs - operand - carry : lhs + operand + carry;
        int overflow = (lhs ^ result) & (subtract ? lhs ^ operand : ~(lhs ^ operand));
        WZ = (ushort)(lhs + 1);
        InternalCycles(RefreshAddress, 7);
        HL = (ushort)result;
        SetFlags(((result >> 8) & (Sign | XY)) | (HL == 0 ? Zero : 0) |
            (((lhs ^ operand ^ result) >> 8) & HalfCarry) | ((overflow >> 13) & ParityOverflow) |
            (subtract ? Subtract : 0) | ((result >> 16) & Carry));
    }

    private byte Rotate(int operation, byte value, bool accumulatorOnly)
    {
        int carryIn = F & Carry;
        int carryOut = (operation & 1) == 0 ? value >> 7 : value & 1;
        byte result = operation switch
        {
            0 => (byte)((value << 1) | carryOut),
            1 => (byte)((value >> 1) | (carryOut << 7)),
            2 => (byte)((value << 1) | carryIn),
            3 => (byte)((value >> 1) | (carryIn << 7)),
            4 => (byte)(value << 1),
            5 => (byte)((value >> 1) | (value & Sign)),
            6 => (byte)((value << 1) | 1),
            _ => (byte)(value >> 1)
        };
        int flags = accumulatorOnly
            ? (F & (Sign | Zero | ParityOverflow)) | (result & XY)
            : SignZeroXY(result) | Parity(result);
        SetFlags(flags | carryOut);
        return result;
    }

    private void AccumulatorOperation(int operation)
    {
        switch (operation)
        {
            case < 4:
                A = Rotate(operation, A, accumulatorOnly: true);
                break;
            case 4:
                DecimalAdjust();
                break;
            case 5:
                A = (byte)~A;
                SetFlags((F & (Sign | Zero | ParityOverflow | Carry)) | (A & XY) | HalfCarry | Subtract);
                break;
            case 6:
            case 7:
                int flags = (F & (Sign | Zero | ParityOverflow)) | (((F ^ Q) | A) & XY);
                if (operation == 6 || (F & Carry) == 0)
                    flags |= Carry;
                else
                    flags |= HalfCarry;
                SetFlags(flags);
                break;
        }
    }

    private void DecimalAdjust()
    {
        int adjustment = (F & HalfCarry) != 0 || (A & 15) > 9 ? 6 : 0;
        bool carry = (F & Carry) != 0 || A > 0x99;
        if (carry)
            adjustment |= 0x60;
        byte result = (byte)(A + ((F & Subtract) != 0 ? -adjustment : adjustment));
        SetFlags(SignZeroXY(result) | Parity(result) | ((A ^ result) & HalfCarry) |
            (F & Subtract) | (carry ? Carry : 0));
        A = result;
    }

    private void RelativeJump(bool taken)
    {
        ushort operand = PC;
        sbyte displacement = (sbyte)FetchByte();
        if (!taken)
            return;
        InternalCycles(operand, 5);
        PC = WZ = (ushort)(PC + displacement);
    }

    private void Call(bool taken)
    {
        WZ = FetchWord();
        if (!taken)
            return;
        InternalCycles((ushort)(PC - 1), 1);
        Push(PC);
        PC = WZ;
    }

    private bool Condition(int condition) => condition switch
    {
        0 => (F & Zero) == 0,
        1 => (F & Zero) != 0,
        2 => (F & Carry) == 0,
        3 => (F & Carry) != 0,
        4 => (F & ParityOverflow) == 0,
        5 => (F & ParityOverflow) != 0,
        6 => (F & Sign) == 0,
        _ => (F & Sign) != 0
    };

    private ushort IndexedAddress(Index index) =>
        WZ = (ushort)(GetPair(2, index) + (sbyte)FetchByte());

    private ushort OperandAddress(Index index)
    {
        if (index == Index.None)
            return HL;
        ushort displacement = PC;
        ushort address = IndexedAddress(index);
        InternalCycles(displacement, 5);
        return address;
    }

    private ushort GetPair(int pair, Index index) => pair switch
    {
        0 => BC,
        1 => DE,
        2 => index == Index.IX ? IX : index == Index.IY ? IY : HL,
        _ => SP
    };

    private void SetPair(int pair, Index index, ushort value)
    {
        switch (pair)
        {
            case 0: BC = value; break;
            case 1: DE = value; break;
            case 2 when index == Index.IX: IX = value; break;
            case 2 when index == Index.IY: IY = value; break;
            case 2: HL = value; break;
            case 3: SP = value; break;
        }
    }

    private byte GetRegister(int register, Index index) => register switch
    {
        0 => B,
        1 => C,
        2 => D,
        3 => E,
        4 => High(GetPair(2, index)),
        5 => Low(GetPair(2, index)),
        7 => A,
        _ => throw new ArgumentOutOfRangeException(nameof(register))
    };

    private void SetRegister(int register, Index index, byte value)
    {
        switch (register)
        {
            case 0: B = value; break;
            case 1: C = value; break;
            case 2: D = value; break;
            case 3: E = value; break;
            case 4: SetPair(2, index, Word(value, Low(GetPair(2, index)))); break;
            case 5: SetPair(2, index, Word(High(GetPair(2, index)), value)); break;
            case 7: A = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(register));
        }
    }

    private void BeginCycle(Z80BusCycle cycle, ushort address)
    {
        int waits = Memory.WaitStates(cycle, address, TStates);
        if (waits > 0)
            Tick(waits);
    }

    private ushort RefreshAddress => Word(I, R);

    private void InternalCycles(ushort address, int count)
    {
        // The 48K ULA can stop the clock while the Z80 holds an address without asserting MREQ.
        for (int i = 0; i < count; i++)
        {
            BeginCycle(Z80BusCycle.Internal, address);
            Tick(1);
        }
    }

    private void Tick(int tStates) => TStates += tStates;

    // A taken JR leaves its destination in WZ. Only batch complete iterations
    // when the next instruction cannot be interrupted.
    internal bool TryRepeatBranch(int cycles, int opcodeFetches)
    {
        if (Halted || IFF1 || nmiPending || InterruptInhibited || LoadedAFromIR)
            return false;

        Tick(cycles);
        R = (byte)((R & 0x80) | ((R + opcodeFetches) & 0x7f));
        WZ = PC;
        Q = 0;
        return true;
    }

    private void EndM1(int tStates)
    {
        Memory.Refresh(RefreshAddress, TStates + tStates - 2);
        Tick(tStates);
        R = (byte)((R & 0x80) | ((R + 1) & 0x7f));
    }

    private byte FetchOpcode(bool advance = true)
    {
        if (interruptInstruction)
            return InterruptByte();
        BeginCycle(Z80BusCycle.OpcodeFetch, PC);
        byte opcode = Memory.ReadMemory(PC);
        if (advance)
            PC++;
        EndM1(4);
        return opcode;
    }

    private byte InterruptByte()
    {
        BeginCycle(Z80BusCycle.InterruptAcknowledge, PC);
        byte value = Memory.AcknowledgeInterrupt(PC);
        EndM1(6);
        return value;
    }

    private byte FetchByte()
    {
        if (interruptInstruction)
        {
            BeginCycle(Z80BusCycle.MemoryRead, PC);
            byte operand = Memory.ReadInterruptOperand(PC);
            Tick(3);
            return operand;
        }
        return Read(PC++);
    }

    private ushort FetchWord()
    {
        byte low = FetchByte();
        return Word(FetchByte(), low);
    }

    private byte Read(ushort address)
    {
        BeginCycle(Z80BusCycle.MemoryRead, address);
        byte value = Memory.ReadMemory(address);
        Tick(3);
        return value;
    }

    private void Write(ushort address, byte value)
    {
        BeginCycle(Z80BusCycle.MemoryWrite, address);
        Tick(3);
        Memory.WriteMemory(address, value);
    }

    private ushort ReadWord(ushort address)
    {
        byte low = Read(address);
        return Word(Read((ushort)(address + 1)), low);
    }

    private void WriteWord(ushort address, ushort value)
    {
        Write(address, Low(value));
        Write((ushort)(address + 1), High(value));
    }

    private void Push(ushort value)
    {
        Write(--SP, High(value));
        Write(--SP, Low(value));
    }

    private ushort Pop()
    {
        byte low = Read(SP++);
        return Word(Read(SP++), low);
    }

    private byte In(ushort port)
    {
        BeginCycle(Z80BusCycle.PortRead, port);
        Tick(3);
        byte value = Memory.ReadPort(port);
        Tick(1);
        return value;
    }

    private void Out(ushort port, byte value)
    {
        BeginCycle(Z80BusCycle.PortWrite, port);
        Memory.WritePort(port, value);
        Tick(4);
    }

    private static ushort Word(byte high, byte low) => (ushort)((high << 8) | low);
    private static byte High(ushort value) => (byte)(value >> 8);
    private static byte Low(ushort value) => (byte)value;
}
