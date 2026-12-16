using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using ZXSpectrum48K.Host;
using ZXSpectrum48K.Spectrum;
using ZXSpectrum48K.Tape;

namespace ZXSpectrum48K.Web;

public partial class App : IDisposable
{
    private const int RomSize = 16 * 1024;
    internal const int MaxTapeSize = 16 * 1024 * 1024;
    private readonly uint[] pixels = new uint[SpectrumDisplay.Width * SpectrumDisplay.Height];
    private readonly float[] samples = new float[Spectrum48K.AudioSamplesPerFrame];
    private byte[] romImage = DefaultRom();
    private Spectrum48K machine;
    private bool typingLoad;
    private TapeDeck Tape => machine.Bus.Tape;
    private bool FastLoadLocked => typingLoad || Tape.IsPlaying || normalSpeedLocked;
    private string TapeStatus => Tape switch
    {
        { FileName: null } => "TAP / TZX",
        _ when typingLoad => "Starting…",
        { AtEnd: true } => "End of tape",
        { IsPlaying: false } => "Stopped",
        _ when paused => "Paused",
        _ when fastLoad => "Fast load",
        _ => "Playing"
    };
    private string romName = "48.rom";
    private string? error;
    private bool paused, fastLoad, normalSpeedLocked, readingFile;
    private bool keyboardVisible = true;
    private int tapeSeconds;
    private DotNetObjectReference<App>? reference;
    private CrtDisplay? softwareCrt;
    private uint[] crtPixels = [];

    [Inject] private IJSRuntime Js { get; set; } = null!;
    private IJSInProcessRuntime Browser => (IJSInProcessRuntime)Js;

    [JSImport("globalThis.spectrum.draw")]
    private static partial void Draw([JSMarshalAs<JSType.MemoryView>] Span<byte> frame);

    [JSImport("globalThis.spectrum.sound")]
    private static partial void Sound([JSMarshalAs<JSType.MemoryView>] Span<byte> audio);

    private static byte[] DefaultRom()
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream("48.rom")!;
        byte[] rom = new byte[RomSize];
        stream.ReadExactly(rom);
        return rom;
    }

    public App() => machine = new(romImage);

    protected override void OnAfterRender(bool firstRender)
    {
        if (!firstRender)
            return;

        reference = DotNetObjectReference.Create(this);
        if (!Browser.Invoke<bool>("spectrum.start", reference))
        {
            softwareCrt = new CrtDisplay(SpectrumDisplay.Width, SpectrumDisplay.Height);
            crtPixels = new uint[softwareCrt.OutputWidth * softwareCrt.OutputHeight];
        }
    }

    [JSInvokable]
    public bool Frame(int frames)
    {
        if (paused)
            return false;

        bool playing = Tape.IsPlaying;
        bool atEnd = Tape.AtEnd;
        if (fastLoad && playing)
        {
            // Yield between bursts so Stop and Pause still work during a custom loader.
            long start = Stopwatch.GetTimestamp();
            do
                machine.RunFrameWithoutOutput(fastTape: true);
            while (Tape.IsPlaying && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 12);
        }
        else
        {
            for (int i = 0; i < frames; i++)
            {
                if (typingLoad)
                    TypeLoad();
                if (fastLoad)
                    machine.RunFrameWithFastTape(pixels, samples);
                else
                    machine.RunFrame(pixels, samples);
                Sound(MemoryMarshal.AsBytes(samples.AsSpan()));
                if (fastLoad && Tape.IsPlaying)
                    break;
            }

            if (softwareCrt is null)
                Draw(MemoryMarshal.AsBytes(pixels.AsSpan()));
            else
            {
                softwareCrt.Render(pixels, crtPixels);
                Draw(MemoryMarshal.AsBytes(crtPixels.AsSpan()));
            }
        }

        int seconds = (int)(Tape.Position / Spectrum48K.ClockRate);
        if (seconds != tapeSeconds || playing != Tape.IsPlaying || atEnd != Tape.AtEnd)
        {
            tapeSeconds = seconds;
            StateHasChanged();
        }
        return fastLoad && Tape.IsPlaying;
    }

    private static string KeyBounds(KeyboardLayout.Key key)
    {
        const double x = 100.0 / KeyboardLayout.ImageWidth, y = 100.0 / KeyboardLayout.ImageHeight;
        return $"left:{key.X * x}%;top:{key.Y * y}%;width:{key.Width * x}%;height:{key.Height * y}%";
    }

    [JSInvokable]
    public int[] Input(int[] keys, bool left, bool right, bool up, bool down, bool backspace)
    {
        if (typingLoad)
            return [];

        SpectrumBus bus = machine.Bus;
        bus.ReleaseKeyboard();
        foreach (int pin in keys)
            bus.SetKey(pin / 5, pin % 5, true);

        if (backspace)
        {
            bus.SetKey(0, 0, true);
            bus.SetKey(4, 0, true);
        }
        if (bus.Joystick == SpectrumJoystick.None)
        {
            bus.ReleaseJoystick();
            // Cursor keys are Caps Shift with 5, 6, 7 or 8.
            if (left || right || up || down) bus.SetKey(0, 0, true);
            if (left) bus.SetKey(3, 4, true);
            if (down) bus.SetKey(4, 4, true);
            if (up) bus.SetKey(4, 3, true);
            if (right) bus.SetKey(4, 2, true);
        }
        else
            bus.SetJoystick(left, right, up, down, bus.IsKeyPressed(7, 0));

        return KeyboardLayout.Artwork.Where(k => bus.IsKeyPressed(k.Row, k.Bit))
            .Select(k => k.Row * 5 + k.Bit).ToArray();
    }

    private void TogglePause()
    {
        paused = !paused;
        Browser.InvokeVoid("spectrum.pause", paused);
    }

    private void ToggleKeyboard()
    {
        keyboardVisible = !keyboardVisible;
        if (!keyboardVisible)
            Browser.InvokeVoid("spectrum.releaseTouches");
    }

    private void Reset()
    {
        machine.PowerCycle();
        PowerOn();
    }

    private void PowerOn()
    {
        typingLoad = false;
        paused = false;
        normalSpeedLocked = false;
        error = null;
        tapeSeconds = 0;
        Browser.InvokeVoid("spectrum.pause", false);
    }

    private void LoadGame((string Name, byte[] Bytes) tape)
    {
        // Keep the running game intact until the replacement tape decodes successfully.
        var next = new Spectrum48K(romImage) { Bus = { Joystick = machine.Bus.Joystick } };
        next.Bus.Tape.Mount(tape.Name, tape.Bytes);
        machine = next;
        PowerOn();
        typingLoad = true;
    }

    private void TypeLoad()
    {
        // Allow the 48K ROM to test RAM, then type J, Symbol Shift+P twice and Enter.
        // Leave eight keyboard scans between quotes so the ROM recognises two presses.
        long frame = machine.FrameNumber - 110;
        if (frame < 0)
            return;

        SpectrumBus bus = machine.Bus;
        bus.ReleaseKeyboard();
        if (frame < 4)
            bus.SetKey(6, 3, true);
        else if (frame is >= 12 and < 16 or >= 24 and < 28)
        {
            bus.SetKey(7, 1, true);
            bus.SetKey(5, 0, true);
        }
        else if (frame is >= 36 and < 40)
            bus.SetKey(6, 0, true);
        else if (frame >= 40)
        {
            typingLoad = false;
            if (!fastLoad)
                Play();
            StateHasChanged();
        }
    }

    private void Play()
    {
        normalSpeedLocked = !fastLoad;
        Tape.TogglePlayback(machine.Cpu.TStates);
    }

    private void Stop()
    {
        if (typingLoad)
        {
            typingLoad = false;
            machine.Bus.ReleaseKeyboard();
        }
        // Normal-speed playback stays locked after rewind or end of tape until Stop.
        if (Tape.IsPlaying)
            Tape.TogglePlayback(machine.Cpu.TStates);
        normalSpeedLocked = false;
    }

    private void Rewind()
    {
        Tape.Rewind();
        tapeSeconds = 0;
    }

    private void Eject()
    {
        if (typingLoad)
            Stop();
        Tape.Eject();
        tapeSeconds = 0;
    }

    private async Task LoadFile(IBrowserFile file, bool rom)
    {
        error = null;
        if (rom && file.Size != RomSize)
        {
            error = "Choose a 16 KiB Spectrum 48K ROM.";
            return;
        }
        if (!rom && file.Size > MaxTapeSize)
        {
            error = "Choose a tape file of 16 MiB or less.";
            return;
        }

        readingFile = true;
        try
        {
            await using var stream = file.OpenReadStream(MaxTapeSize);
            byte[] bytes = new byte[file.Size];
            await stream.ReadExactlyAsync(bytes);
            if (rom)
            {
                romImage = bytes;
                machine = new Spectrum48K(romImage) { Bus = { Joystick = machine.Bus.Joystick } };
                romName = file.Name;
                PowerOn();
            }
            else
            {
                Tape.Mount(file.Name, bytes);
                if (typingLoad)
                    Stop();
                normalSpeedLocked = false;
                tapeSeconds = 0;
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or Microsoft.JSInterop.JSException)
        {
            error = exception.Message;
        }
        finally
        {
            readingFile = false;
        }
    }

    private static string Counter(long seconds) => $"{seconds / 60:00}:{seconds % 60:00}";

    public void Dispose()
    {
        Browser.InvokeVoid("spectrum.stop");
        reference?.Dispose();
    }
}
