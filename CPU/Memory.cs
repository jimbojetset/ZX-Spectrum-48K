namespace ZXSpectrum48K.CPU;

public sealed class Memory(int size = 0x10000)
{
    private readonly byte[] ram = new byte[size is > 0 and <= 0x10000
        ? size
        : throw new ArgumentOutOfRangeException(nameof(size))];

    public byte this[ushort address]
    {
        get => ram[address];
        set => ram[address] = value;
    }

    public void Load(ReadOnlySpan<byte> data, ushort address = 0) =>
        data.CopyTo(ram.AsSpan(address));

    internal void ClearFrom(int address) => ram.AsSpan(address).Clear();
}
