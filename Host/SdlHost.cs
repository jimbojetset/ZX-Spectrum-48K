using System.Diagnostics;
using System.Runtime.InteropServices;
using ZXSpectrum48K.Spectrum;
using ZXSpectrum48K.Tape;

namespace ZXSpectrum48K.Host;

internal sealed class SdlHost : IDisposable
{
    private const string WindowTitle = "ZX Spectrum 48K";
    private const int K = 14;
    private const int P = 19;
    private const int R = 21;
    private const int S = 22;
    private const int Escape = 41;
    private const int Backspace = 42;
    private const int F6 = 63;
    private const int F7 = 64;
    private const int F12 = 69;
    private const int Right = 79;
    private const int Left = 80;
    private const int Down = 81;
    private const int Up = 82;
    private const int Space = 44;
    private const int LeftControl = 224;
    private const int LeftShift = 225;
    private const int RightControl = 228;
    private const int RightShift = 229;
    private const int KeyboardSeparatorHeight = 4;
    private const double CrtOpeningLeft = 181d / 3840;
    private const double CrtOpeningTop = 166d / 2880;
    private const double CrtOpeningRight = 3622d / 3840;
    private const double CrtOpeningBottom = 2716d / 2880;
    private const int CrtViewportOverscan = 1;
    internal static double DefaultGameViewportZoom { get; set; } = 1.00;

    private readonly Spectrum48K spectrum;
    private readonly bool fastTape;
    private readonly uint[] pixels = new uint[SpectrumDisplay.Width * SpectrumDisplay.Height];
    private readonly uint[] crtPixels;
    private readonly CrtDisplay crtDisplay = new(SpectrumDisplay.Width, SpectrumDisplay.Height);
    private readonly float[] audio = new float[Spectrum48K.AudioSamplesPerFrame];
    private readonly HashSet<int> pressedScancodes = [];
    private readonly IntPtr window;
    private readonly uint windowId;
    private readonly IntPtr renderer;
    private readonly IntPtr texture;
    private readonly IntPtr crtBezelTexture;
    private readonly IntPtr keyboardTexture;
    private readonly Sdl.Rect displaySource;
    private readonly Sdl.Rect crtBounds;
    private readonly Sdl.Rect displayBounds;
    private readonly Sdl.Rect keyboardBounds;
    private readonly RubberKeyboard rubberKeyboard;
    private uint audioDevice;
    private bool keyboardVisible = true, paused;
    private bool disposed;

    public SdlHost(Spectrum48K spectrum, int scale, bool fastTape)
    {
        this.spectrum = spectrum;
        this.fastTape = fastTape;
        crtPixels = new uint[crtDisplay.OutputWidth * crtDisplay.OutputHeight];
        int initialWindowWidth = SpectrumDisplay.Width * scale;
        int initialDisplayHeight = SpectrumDisplay.Height * scale;
        int initialKeyboardHeight = (int)Math.Round(
            (double)KeyboardLayout.ImageHeight * initialWindowWidth / KeyboardLayout.ImageWidth);
        int initialWindowHeight = initialDisplayHeight + KeyboardSeparatorHeight + initialKeyboardHeight;

        if (Sdl.SDL_Init(Sdl.InitVideo | Sdl.InitAudio) != 0)
            throw new InvalidOperationException($"SDL could not start: {Sdl.Error}");

        try
        {
            Sdl.SDL_SetHint("SDL_RENDER_SCALE_QUALITY", "nearest");
            window = Sdl.SDL_CreateWindow(WindowTitle, Sdl.WindowPositionCentered, Sdl.WindowPositionCentered,
                initialWindowWidth, initialWindowHeight,
                Sdl.WindowResizable | Sdl.WindowAllowHighDpi);
            if (window == IntPtr.Zero)
                throw new InvalidOperationException($"SDL could not create a window: {Sdl.Error}");
            windowId = Sdl.SDL_GetWindowID(window);

            renderer = Sdl.SDL_CreateRenderer(window, -1, Sdl.RendererAccelerated);
            if (renderer == IntPtr.Zero)
                throw new InvalidOperationException($"SDL could not create a renderer: {Sdl.Error}");

            Sdl.SDL_RenderSetLogicalSize(renderer, SpectrumDisplay.Width, SpectrumDisplay.Height);
            texture = Sdl.SDL_CreateTexture(renderer, Sdl.PixelFormatArgb8888, Sdl.TextureAccessStreaming,
                crtDisplay.OutputWidth, crtDisplay.OutputHeight);
            if (texture == IntPtr.Zero)
                throw new InvalidOperationException($"SDL could not create a screen texture: {Sdl.Error}");
            // CrtDisplay already softens the warped raster. A second linear pass
            // blurs the Spectrum's eight-pixel character strokes unnecessarily.
            Sdl.SDL_SetTextureScaleMode(texture, Sdl.ScaleNearest);

            string bezelPath = Path.Combine(AppContext.BaseDirectory, "Assets", "CRTbezel.png");
            crtBezelTexture = Sdl.IMG_LoadTexture(renderer, bezelPath);
            if (crtBezelTexture == IntPtr.Zero)
                throw new InvalidOperationException($"SDL could not load the CRT bezel: {Sdl.Error}");
            Sdl.SDL_SetTextureBlendMode(crtBezelTexture, Sdl.BlendModeBlend);
            Sdl.SDL_SetTextureScaleMode(crtBezelTexture, Sdl.ScaleLinear);

            string keyboardPath = Path.Combine(AppContext.BaseDirectory, "Assets", "keyboard.png");
            keyboardTexture = Sdl.IMG_LoadTexture(renderer, keyboardPath);
            if (keyboardTexture == IntPtr.Zero)
                throw new InvalidOperationException($"SDL could not load the keyboard image: {Sdl.Error}");

            if (Sdl.SDL_QueryTexture(keyboardTexture, IntPtr.Zero, IntPtr.Zero,
                    out int keyboardWidth, out int keyboardHeight) != 0 || keyboardWidth <= 0 || keyboardHeight <= 0)
                throw new InvalidOperationException($"SDL could not read the keyboard image size: {Sdl.Error}");

            int fittedKeyboardHeight = (int)Math.Round((double)keyboardHeight * initialWindowWidth / keyboardWidth);
            initialWindowHeight = initialDisplayHeight + KeyboardSeparatorHeight + fittedKeyboardHeight;
            Sdl.SDL_SetWindowSize(window, initialWindowWidth, initialWindowHeight);
            Sdl.SDL_RenderSetLogicalSize(renderer, initialWindowWidth, initialWindowHeight);
            Sdl.SDL_SetRenderDrawColor(renderer, 0, 0, 0, 255);
            Sdl.SDL_SetTextureScaleMode(keyboardTexture, Sdl.ScaleLinear);
            int left = (int)Math.Round(CrtOpeningLeft * initialWindowWidth);
            int top = (int)Math.Round(CrtOpeningTop * initialDisplayHeight);
            int right = (int)Math.Round(CrtOpeningRight * initialWindowWidth);
            int bottom = (int)Math.Round(CrtOpeningBottom * initialDisplayHeight);
            int viewportOverscan = CrtViewportOverscan * scale;
            crtBounds = new Sdl.Rect(
                left - viewportOverscan,
                top - viewportOverscan,
                right - left + 2 * viewportOverscan,
                bottom - top + 2 * viewportOverscan);
            int sourceWidth = (int)Math.Round(crtDisplay.OutputWidth / DefaultGameViewportZoom);
            int sourceHeight = (int)Math.Round(crtDisplay.OutputHeight / DefaultGameViewportZoom);
            double viewportAspect = (double)crtBounds.Width / crtBounds.Height;
            if ((double)sourceWidth / sourceHeight < viewportAspect)
                sourceHeight = (int)Math.Round(sourceWidth / viewportAspect);
            else
                sourceWidth = (int)Math.Round(sourceHeight * viewportAspect);
            displaySource = new Sdl.Rect(
                (crtDisplay.OutputWidth - sourceWidth) / 2,
                (crtDisplay.OutputHeight - sourceHeight) / 2,
                sourceWidth,
                sourceHeight);
            displayBounds = new Sdl.Rect(0, 0, initialWindowWidth, initialDisplayHeight);
            keyboardBounds = new Sdl.Rect(0, initialDisplayHeight + KeyboardSeparatorHeight,
                initialWindowWidth, fittedKeyboardHeight);
            rubberKeyboard = new RubberKeyboard(keyboardBounds);

            Array.Fill(pixels, 0xff000000u);
            UploadScreen();
            UpdateTapeTitle();
            OpenAudio();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Run()
    {
        var timer = Stopwatch.StartNew();
        long nextFrame = 0;
        bool running = true;

        while (running)
        {
            while (Sdl.SDL_PollEvent(out Sdl.Event @event) != 0)
            {
                if (@event.Type == Sdl.EventQuit)
                {
                    running = false;
                }
                else if (@event.Type == Sdl.EventWindow)
                {
                    if (@event.Window.WindowId == windowId)
                    {
                        if (@event.Window.Event == Sdl.WindowClose)
                            running = false;
                        else if (@event.Window.Event == Sdl.WindowFocusLost)
                            ReleaseInput();
                    }
                }
                else if (@event.Type == Sdl.EventDropFile)
                {
                    MountDroppedTape(@event.Drop.File);
                }
                else if (@event.Type == Sdl.EventDropText)
                {
                    Sdl.SDL_free(@event.Drop.File);
                }
                else if (@event.Type is Sdl.EventMouseButtonDown or Sdl.EventMouseButtonUp)
                {
                    HandleKeyboardClick(@event.MouseButton);
                }
                else if (@event.Type is Sdl.EventKeyDown or Sdl.EventKeyUp)
                {
                    int scancode = @event.Key.Keysym.Scancode;
                    bool pressed = @event.Type == Sdl.EventKeyDown;
                    if (pressed && @event.Key.Repeat != 0)
                        continue;

                    bool controlHeld = (@event.Key.Keysym.Modifiers & Sdl.ModCtrl) != 0 ||
                        pressedScancodes.Contains(LeftControl) || pressedScancodes.Contains(RightControl);
                    if (pressed && (scancode is K or P or R or S) && controlHeld)
                    {
                        switch (scancode)
                        {
                            case K: ToggleKeyboard(); break;
                            case P:
                                TogglePause();
                                nextFrame = timer.ElapsedTicks;
                                break;
                            case R:
                                PowerCycle();
                                nextFrame = timer.ElapsedTicks;
                                break;
                            case S: SaveScreenshot(); break;
                        }
                    }
                    else if (pressed && scancode == Escape)
                    {
                        running = false;
                    }
                    else if (scancode is F6 or F7 or F12)
                    {
                        if (!pressed)
                            continue;

                        if (scancode == F6)
                            spectrum.Bus.Tape.TogglePlayback(spectrum.Cpu.TStates);
                        else if (scancode == F7)
                            spectrum.Bus.Tape.Rewind();
                        else
                        {
                            ReleaseInput();
                            spectrum.Reset();
                            if (paused)
                            {
                                SpectrumDisplay.Render(spectrum.Bus, spectrum.FrameNumber, pixels);
                                UploadScreen();
                            }
                        }

                        UpdateTapeTitle();
                    }
                    else
                    {
                        if (pressed)
                            pressedScancodes.Add(scancode);
                        else
                            pressedScancodes.Remove(scancode);
                        RebuildKeyboard();
                    }
                }
            }

            if (!running)
                break;

            if (paused)
            {
                PresentFrame();
                if (rubberKeyboard.FinishFrame())
                    RebuildKeyboard();
                Sdl.SDL_Delay(20);
                continue;
            }

            bool tapeWasPlaying = spectrum.Bus.Tape.IsPlaying;
            bool tapeWasAtEnd = spectrum.Bus.Tape.AtEnd;
            if (fastTape && tapeWasPlaying)
            {
                spectrum.RunFrameWithoutOutput(fastTape: true);
                if (rubberKeyboard.FinishFrame())
                    RebuildKeyboard();
                if (!spectrum.Bus.Tape.IsPlaying)
                    UpdateTapeTitle();
                nextFrame = timer.ElapsedTicks;
                continue;
            }

            if (fastTape)
                spectrum.RunFrameWithFastTape(pixels, audio);
            else
                spectrum.RunFrame(pixels, audio);
            if ((!tapeWasPlaying && spectrum.Bus.Tape.IsPlaying) ||
                (tapeWasPlaying && !spectrum.Bus.Tape.IsPlaying) ||
                (!tapeWasAtEnd && spectrum.Bus.Tape.AtEnd))
                UpdateTapeTitle();
            UploadScreen();
            PresentFrame();
            if (rubberKeyboard.FinishFrame())
                RebuildKeyboard();

            if (audioDevice != 0)
            {
                QueueAudio();
                while (Sdl.SDL_GetQueuedAudioSize(audioDevice) > audio.Length * sizeof(float) * 3)
                    Sdl.SDL_Delay(1);
            }
            else
            {
                nextFrame += Stopwatch.Frequency / Spectrum48K.FramesPerSecond;
                while (timer.ElapsedTicks < nextFrame)
                    Sdl.SDL_Delay(1);
            }
        }
    }

    private void TogglePause()
    {
        paused = !paused;
        if (audioDevice != 0)
        {
            Sdl.SDL_PauseAudioDevice(audioDevice, paused ? 1 : 0);
            if (paused)
                Sdl.SDL_ClearQueuedAudio(audioDevice);
        }
        UpdateTapeTitle();
    }

    private void PowerCycle()
    {
        ReleaseInput();
        spectrum.PowerCycle();
        paused = false;
        if (audioDevice != 0)
        {
            Sdl.SDL_ClearQueuedAudio(audioDevice);
            Sdl.SDL_PauseAudioDevice(audioDevice, 0);
        }
        Array.Fill(pixels, 0xff000000u);
        UploadScreen();
        UpdateTapeTitle();
    }

    private unsafe void SaveScreenshot()
    {
        try
        {
            string folder = Path.GetFullPath("Screenshots");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, $"spectrum-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}.png");
            fixed (uint* frame = pixels)
            {
                IntPtr surface = Sdl.SDL_CreateRGBSurfaceWithFormatFrom((IntPtr)frame,
                    SpectrumDisplay.Width, SpectrumDisplay.Height, 32,
                    SpectrumDisplay.Width * sizeof(uint), Sdl.PixelFormatArgb8888);
                if (surface == IntPtr.Zero)
                {
                    Console.Error.WriteLine($"Could not capture screenshot: {Sdl.Error}");
                    return;
                }

                try
                {
                    if (Sdl.IMG_SavePNG(surface, file) == 0)
                        Console.WriteLine($"Screenshot saved to {file}");
                    else
                        Console.Error.WriteLine($"Could not save screenshot: {Sdl.Error}");
                }
                finally
                {
                    Sdl.SDL_FreeSurface(surface);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not save screenshot: {error.Message}");
        }
    }

    private void ToggleKeyboard()
    {
        keyboardVisible = !keyboardVisible;
        if (!keyboardVisible)
        {
            rubberKeyboard.Clear();
            RebuildKeyboard();
        }

        int logicalHeight = keyboardVisible ? keyboardBounds.Y + keyboardBounds.Height : displayBounds.Height;
        Sdl.SDL_GetWindowSize(window, out int windowWidth, out _);
        int windowHeight = (int)Math.Round((double)logicalHeight * windowWidth / displayBounds.Width);
        Sdl.SDL_SetWindowSize(window, windowWidth, windowHeight);
        Sdl.SDL_RenderSetLogicalSize(renderer, displayBounds.Width, logicalHeight);
    }

    private void HandleKeyboardClick(Sdl.MouseButtonEvent click)
    {
        if (!keyboardVisible || click.WindowId != windowId || click.Button != Sdl.MouseButtonLeft)
            return;

        if (click.Type == Sdl.EventMouseButtonUp)
            rubberKeyboard.Release();
        // SDL scales mouse events into the renderer's logical coordinates.
        else if (rubberKeyboard.Press(click.X, click.Y))
            RebuildKeyboard();
    }

    private void ReleaseInput()
    {
        pressedScancodes.Clear();
        rubberKeyboard.Clear();
        spectrum.Bus.ReleaseKeyboard();
        spectrum.Bus.ReleaseJoystick();
    }

    private void MountDroppedTape(IntPtr file)
    {
        try
        {
            string? path = Marshal.PtrToStringUTF8(file);
            if (path is null)
                return;

            spectrum.Bus.Tape.Mount(path);
            UpdateTapeTitle();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine(error.Message);
            Sdl.SDL_SetWindowTitle(window, $"{WindowTitle} — {error.Message}");
        }
        finally
        {
            Sdl.SDL_free(file);
        }
    }

    private void UpdateTapeTitle()
    {
        TapeDeck tape = spectrum.Bus.Tape;
        string title = WindowTitle;
        if (tape.FileName is { } name)
        {
            string status = tape.IsPlaying
                ? (fastTape ? "Fast playing" : "Playing")
                : tape.AtEnd ? "End of tape · F7 to rewind"
                : fastTape ? "Fast load ready" : "Paused · F6 to play";
            title = $"{WindowTitle} — {name} — {status}";
        }
        if (paused)
            title += " — Emulation paused";

        Sdl.SDL_SetWindowTitle(window, title);
    }

    private void OpenAudio()
    {
        var desired = new Sdl.AudioSpec
        {
            Frequency = 44_100,
            Format = Sdl.AudioF32System,
            Channels = 1,
            Samples = 1024
        };

        audioDevice = Sdl.SDL_OpenAudioDevice(IntPtr.Zero, 0, ref desired, out Sdl.AudioSpec obtained, 0);
        if (audioDevice != 0)
            Sdl.SDL_PauseAudioDevice(audioDevice, 0);
        else
            Console.Error.WriteLine($"Audio disabled: {Sdl.Error}");
    }

    private unsafe void UploadScreen()
    {
        crtDisplay.Render(pixels, crtPixels);
        fixed (uint* frame = crtPixels)
            Sdl.SDL_UpdateTexture(texture, IntPtr.Zero, (IntPtr)frame, crtDisplay.OutputWidth * sizeof(uint));
    }

    private void PresentFrame()
    {
        Sdl.SDL_RenderClear(renderer);
        Sdl.SDL_RenderCopy(renderer, texture, in displaySource, in crtBounds);
        Sdl.SDL_RenderCopy(renderer, crtBezelTexture, IntPtr.Zero, in displayBounds);
        if (keyboardVisible)
            DrawKeyboard();
        Sdl.SDL_RenderPresent(renderer);
    }

    private void DrawKeyboard()
    {
        Sdl.SDL_RenderCopy(renderer, keyboardTexture, IntPtr.Zero, in keyboardBounds);
        Sdl.SDL_SetRenderDrawBlendMode(renderer, Sdl.BlendModeBlend);
        Sdl.SDL_SetRenderDrawColor(renderer, 0, 0, 0, 76);
        foreach (KeyboardLayout.Key key in rubberKeyboard.Keys)
        {
            if (!spectrum.Bus.IsKeyPressed(key.Row, key.Bit))
                continue;

            int x = key.X, y = key.Y;
            int width = key.Width, height = key.Height;
            int corner = Math.Max(1, height / 10);
            Sdl.SDL_RenderFillRect(renderer, new Sdl.Rect(x + corner, y, width - 2 * corner, corner));
            Sdl.SDL_RenderFillRect(renderer, new Sdl.Rect(x, y + corner, width, height - 2 * corner));
            Sdl.SDL_RenderFillRect(renderer, new Sdl.Rect(x + corner, y + height - corner, width - 2 * corner, corner));
        }
        Sdl.SDL_SetRenderDrawColor(renderer, 0, 0, 0, 255);
    }

    private unsafe void QueueAudio()
    {
        fixed (float* samples = audio)
            Sdl.SDL_QueueAudio(audioDevice, (IntPtr)samples, (uint)(audio.Length * sizeof(float)));
    }

    private void RebuildKeyboard()
    {
        spectrum.Bus.ReleaseKeyboard();
        foreach (int scancode in pressedScancodes)
            MapKey(scancode);
        rubberKeyboard.Apply(spectrum.Bus);

        if (spectrum.Bus.Joystick != SpectrumJoystick.None)
        {
            spectrum.Bus.SetJoystick(
                pressedScancodes.Contains(Left),
                pressedScancodes.Contains(Right),
                pressedScancodes.Contains(Up),
                pressedScancodes.Contains(Down),
                pressedScancodes.Contains(Space));
        }
    }

    private void MapKey(int scancode)
    {
        if (spectrum.Bus.Joystick != SpectrumJoystick.None &&
            scancode is Left or Right or Up or Down)
            return;

        (int Row, int Bit)? key = scancode switch
        {
            29 => (0, 1), 27 => (0, 2), 6 => (0, 3), 25 => (0, 4),
            4 => (1, 0), S => (1, 1), 7 => (1, 2), 9 => (1, 3), 10 => (1, 4),
            20 => (2, 0), 26 => (2, 1), 8 => (2, 2), R => (2, 3), 23 => (2, 4),
            30 => (3, 0), 31 => (3, 1), 32 => (3, 2), 33 => (3, 3), 34 => (3, 4),
            39 => (4, 0), 38 => (4, 1), 37 => (4, 2), 36 => (4, 3), 35 => (4, 4),
            P => (5, 0), 18 => (5, 1), 12 => (5, 2), 24 => (5, 3), 28 => (5, 4),
            40 => (6, 0), 15 => (6, 1), K => (6, 2), 13 => (6, 3), 11 => (6, 4),
            Space => (7, 0), 16 => (7, 2), 17 => (7, 3), 5 => (7, 4),
            LeftShift => (0, 0), RightShift => (7, 1),
            _ => null
        };

        if (key is { } mapped)
        {
            spectrum.Bus.SetKey(mapped.Row, mapped.Bit, true);
            return;
        }

        (int Row, int Bit)? digit = scancode switch
        {
            Left => (3, 4),      // 5
            Down => (4, 4),      // 6
            Up => (4, 3),        // 7
            Right => (4, 2),     // 8
            Backspace => (4, 0), // 0
            _ => null
        };
        if (digit is { } number)
        {
            spectrum.Bus.SetKey(0, 0, true);
            spectrum.Bus.SetKey(number.Row, number.Bit, true);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        if (audioDevice != 0)
            Sdl.SDL_CloseAudioDevice(audioDevice);
        if (texture != IntPtr.Zero)
            Sdl.SDL_DestroyTexture(texture);
        if (crtBezelTexture != IntPtr.Zero)
            Sdl.SDL_DestroyTexture(crtBezelTexture);
        if (keyboardTexture != IntPtr.Zero)
            Sdl.SDL_DestroyTexture(keyboardTexture);
        if (renderer != IntPtr.Zero)
            Sdl.SDL_DestroyRenderer(renderer);
        if (window != IntPtr.Zero)
            Sdl.SDL_DestroyWindow(window);
        Sdl.SDL_Quit();
    }
}
