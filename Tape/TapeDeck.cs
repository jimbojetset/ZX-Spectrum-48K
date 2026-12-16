namespace ZXSpectrum48K.Tape;

public sealed class TapeDeck
{
    private const float MonitorAmplitude = 0.14f;

    private readonly List<EarEdge> monitorEdges = [];
    private IReadOnlyList<TapeBlock>? tape;
    private IEnumerator<TapePulse>? pulses;
    private int blockIndex;
    private long blockStartPosition;
    private long nextPulseAt;
    private long pulseEndPosition;
    private long advancedTo;
    private bool earHigh;
    private bool toggleAtEnd;
    private bool monitorHigh;
    private bool monitorFrameHigh;

    public string? FileName { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool AtEnd => tape is not null && pulses is null;
    internal long Duration { get; private set; }
    // nextPulseAt is an absolute CPU clock while playing and the remaining pulse length when stopped.
    internal long Position => pulseEndPosition - (IsPlaying ? nextPulseAt - advancedTo : nextPulseAt);
    internal long NextEdge(bool high) => IsPlaying && earHigh == high ? nextPulseAt : 0;
    internal float MonitorFrameAmplitude => monitorFrameHigh ? MonitorAmplitude : 0;

    public void Mount(string path)
    {
        string name = Path.GetFileName(path);
        Mount(name, File.ReadAllBytes(path));
    }

    internal void Mount(string name, byte[] bytes)
    {
        IReadOnlyList<TapeBlock> decoded = TapeImage.Decode(bytes, Path.GetExtension(name));
        tape = decoded;
        FileName = name;
        Rewind();
    }

    public void Eject()
    {
        tape = null;
        FileName = null;
        Rewind();
    }

    public void Rewind()
    {
        OpenBlock(0);
        IsPlaying = earHigh = toggleAtEnd = false;
        nextPulseAt = 0;
        SetMonitorLevel(advancedTo, false);
    }

    internal void Reset()
    {
        Rewind();
        monitorEdges.Clear();
        advancedTo = 0;
        monitorFrameHigh = false;
    }

    public void TogglePlayback(long tState)
    {
        if (IsPlaying)
        {
            AdvanceTo(tState);
            if (IsPlaying)
            {
                nextPulseAt -= tState;
                IsPlaying = false;
                SetMonitorLevel(tState, false);
            }
        }
        else if (pulses is not null)
        {
            nextPulseAt += tState;
            IsPlaying = true;
            SetMonitorLevel(tState, earHigh);
            AdvanceTo(tState);
        }
    }

    internal bool ReadEar(long tState, bool externalEar)
    {
        if (IsPlaying)
            return AdvanceTo(tState);
        return AtEnd ? earHigh : externalEar;
    }

    internal bool AdvanceTo(long tState)
    {
        advancedTo = tState;
        while (IsPlaying && tState >= nextPulseAt)
        {
            if (toggleAtEnd)
                earHigh = !earHigh;

            if (!MoveNextPulse(out TapePulse pulse))
            {
                IsPlaying = false;
                SetMonitorLevel(nextPulseAt, false);
                nextPulseAt = 0;
                break;
            }

            if (pulse == TapePulse.Stop)
            {
                IsPlaying = earHigh = toggleAtEnd = false;
                SetMonitorLevel(nextPulseAt, false);
                nextPulseAt = 0;
                break;
            }

            earHigh = pulse.Level ?? earHigh;
            toggleAtEnd = pulse.ToggleAtEnd;
            SetMonitorLevel(nextPulseAt, earHigh);
            nextPulseAt += pulse.Duration;
            pulseEndPosition += pulse.Duration;
        }

        return earHigh;
    }

    internal bool TryTakeFastBlock(long tState, out byte[] block)
    {
        block = [];
        AdvanceTo(tState);
        if (!IsPlaying)
            return false;

        // The ROM can still synchronise during the pilot, but not after data has begun.
        TapeBlock current = tape![blockIndex];
        if (current.StandardData is not { } standardData || Position - blockStartPosition >= current.PilotDuration)
            return false;

        block = standardData;
        pulseEndPosition = blockStartPosition + current.Duration;
        OpenBlock(blockIndex + 1);
        nextPulseAt = tState;
        earHigh = toggleAtEnd = false;
        SetMonitorLevel(tState, false);
        // A custom loader may unpack itself during the silence after its ROM block.
        // Run that gap at fast tape speed, keeping the first pilot pulse in place.
        if (pulses is not null && tape[blockIndex].StandardData is null && tape[blockIndex] != TapeBlock.Stop)
            nextPulseAt += current.TrailingPause;
        AdvanceTo(tState);
        return true;
    }

    private bool MoveNextPulse(out TapePulse pulse)
    {
        while (pulses is not null)
        {
            if (pulses.MoveNext())
            {
                pulse = pulses.Current;
                return true;
            }

            OpenBlock(blockIndex + 1);
        }

        pulse = default;
        return false;
    }

    private void OpenBlock(int index)
    {
        pulses?.Dispose();
        blockIndex = index;
        pulses = tape is not null && index < tape.Count ? tape[index].Pulses.GetEnumerator() : null;

        // A TZX may contain several independent loads. Keep the completed counter
        // visible at a stop until Play advances into the next recording.
        if (index == 0 || (pulses is not null && tape![index - 1] == TapeBlock.Stop))
        {
            pulseEndPosition = 0;
            Duration = 0;
            if (tape is not null)
                for (int i = index; i < tape.Count && tape[i] != TapeBlock.Stop; i++)
                    Duration += tape[i].Duration;
        }
        blockStartPosition = pulseEndPosition;
    }

    internal void FillMonitorAudio(long frameStart, long frameEnd, Span<float> samples)
    {
        int edge = 0;
        int sample = 0;
        long duration = frameEnd - frameStart;

        while (edge < monitorEdges.Count && monitorEdges[edge].TState < frameEnd)
        {
            EarEdge change = monitorEdges[edge++];
            long offset = change.TState - frameStart;
            int nextSample = offset <= 0 ? 0 : (int)((offset * samples.Length + duration - 1) / duration);
            samples[sample..nextSample].Fill(MonitorFrameAmplitude);
            sample = nextSample;
            monitorFrameHigh = change.High;
        }

        samples[sample..].Fill(MonitorFrameAmplitude);
        if (edge > 0)
            monitorEdges.RemoveRange(0, edge);
    }

    private void SetMonitorLevel(long tState, bool high)
    {
        if (monitorHigh == high)
            return;

        monitorHigh = high;
        monitorEdges.Add(new EarEdge(tState, high));
    }

    private readonly record struct EarEdge(long TState, bool High);
}

internal readonly record struct TapePulse(int Duration, bool? Level = null, bool ToggleAtEnd = true)
{
    public static readonly TapePulse Stop = new(-1);
}
