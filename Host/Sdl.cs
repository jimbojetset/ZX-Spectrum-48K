using System.Reflection;
using System.Runtime.InteropServices;

namespace ZXSpectrum48K.Host;

internal static class Sdl
{
    private const string Library = "SDL2";
    private const string ImageLibrary = "SDL2_image";

    public const uint InitVideo = 0x00000020;
    public const uint InitAudio = 0x00000010;
    public const uint WindowResizable = 0x00000020;
    public const uint WindowAllowHighDpi = 0x00002000;
    public const uint RendererAccelerated = 0x00000002;
    public const int BlendModeBlend = 1;
    public const int ModCtrl = 0x00c0;
    public const int WindowPositionCentered = 0x2fff0000;
    public const uint PixelFormatArgb8888 = 372645892;
    public const int TextureAccessStreaming = 1;
    public const ushort AudioF32System = 0x8120;
    public const uint EventQuit = 0x100;
    public const uint EventWindow = 0x200;
    public const uint EventKeyDown = 0x300;
    public const uint EventKeyUp = 0x301;
    public const uint EventMouseButtonDown = 0x401;
    public const uint EventMouseButtonUp = 0x402;
    public const uint EventDropFile = 0x1000;
    public const uint EventDropText = 0x1001;
    public const byte WindowFocusLost = 13;
    public const byte WindowClose = 14;
    public const byte MouseButtonLeft = 1;
    public const int ScaleNearest = 0;
    public const int ScaleLinear = 1;

    static Sdl()
    {
        NativeLibrary.SetDllImportResolver(typeof(Sdl).Assembly, ResolveLibrary);
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_Init(uint flags);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_Quit();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr SDL_GetError();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr SDL_CreateWindow([MarshalAs(UnmanagedType.LPUTF8Str)] string title,
        int x, int y, int width, int height, uint flags);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_DestroyWindow(IntPtr window);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint SDL_GetWindowID(IntPtr window);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_SetWindowSize(IntPtr window, int width, int height);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_GetWindowSize(IntPtr window, out int width, out int height);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_SetWindowTitle(IntPtr window, [MarshalAs(UnmanagedType.LPUTF8Str)] string title);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr SDL_CreateRenderer(IntPtr window, int index, uint flags);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_DestroyRenderer(IntPtr renderer);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_RenderSetLogicalSize(IntPtr renderer, int width, int height);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr SDL_CreateTexture(IntPtr renderer, uint format, int access, int width, int height);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_DestroyTexture(IntPtr texture);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_QueryTexture(IntPtr texture, IntPtr format, IntPtr access, out int width, out int height);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_SetTextureScaleMode(IntPtr texture, int scaleMode);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_SetTextureBlendMode(IntPtr texture, int blendMode);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_UpdateTexture(IntPtr texture, IntPtr rectangle, IntPtr pixels, int pitch);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr SDL_CreateRGBSurfaceWithFormatFrom(IntPtr pixels, int width, int height,
        int depth, int pitch, uint format);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_FreeSurface(IntPtr surface);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_RenderClear(IntPtr renderer);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_SetRenderDrawColor(IntPtr renderer, byte red, byte green, byte blue, byte alpha);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_SetRenderDrawBlendMode(IntPtr renderer, int blendMode);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_RenderFillRect(IntPtr renderer, in Rect rect);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_RenderCopy(IntPtr renderer, IntPtr texture, IntPtr source, in Rect destination);

    [DllImport(Library, EntryPoint = "SDL_RenderCopy", CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_RenderCopy(IntPtr renderer, IntPtr texture, in Rect source, in Rect destination);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_RenderPresent(IntPtr renderer);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_PollEvent(out Event @event);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_free(IntPtr memory);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint SDL_OpenAudioDevice(IntPtr device, int capture, ref AudioSpec desired,
        out AudioSpec obtained, int allowedChanges);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_CloseAudioDevice(uint device);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_PauseAudioDevice(uint device, int pause);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_QueueAudio(uint device, IntPtr data, uint length);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_ClearQueuedAudio(uint device);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint SDL_GetQueuedAudioSize(uint device);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_Delay(uint milliseconds);

    [DllImport(ImageLibrary, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr IMG_LoadTexture(IntPtr renderer, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport(ImageLibrary, CallingConvention = CallingConvention.Cdecl)]
    public static extern int IMG_SavePNG(IntPtr surface, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    public static string Error => Marshal.PtrToStringUTF8(SDL_GetError()) ?? "Unknown SDL error";

    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName is not (Library or ImageLibrary))
            return IntPtr.Zero;

        string[] candidates = OperatingSystem.IsMacOS()
            ? [$"/opt/homebrew/lib/lib{libraryName}.dylib", $"/usr/local/lib/lib{libraryName}.dylib",
                $"lib{libraryName}-2.0.0.dylib"]
            : OperatingSystem.IsWindows()
                ? [$"{libraryName}.dll"]
                : [$"lib{libraryName}-2.0.so.0", $"lib{libraryName}.so"];

        foreach (string candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, out IntPtr handle))
                return handle;
        }

        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioSpec
    {
        public int Frequency;
        public ushort Format;
        public byte Channels;
        public byte Silence;
        public ushort Samples;
        public ushort Padding;
        public uint Size;
        public IntPtr Callback;
        public IntPtr UserData;
    }

    [StructLayout(LayoutKind.Explicit, Size = 56)]
    public struct Event
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(0)] public KeyboardEvent Key;
        [FieldOffset(0)] public MouseButtonEvent MouseButton;
        [FieldOffset(0)] public DropEvent Drop;
        [FieldOffset(0)] public WindowEvent Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MouseButtonEvent
    {
        public uint Type;
        public uint Timestamp;
        public uint WindowId;
        public uint Which;
        public byte Button;
        public byte State;
        public byte Clicks;
        public byte Padding;
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowEvent
    {
        public uint Type;
        public uint Timestamp;
        public uint WindowId;
        public byte Event;
        public byte Padding1;
        public byte Padding2;
        public byte Padding3;
        public int Data1;
        public int Data2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public readonly struct Rect(int x, int y, int width, int height)
    {
        public readonly int X = x;
        public readonly int Y = y;
        public readonly int Width = width;
        public readonly int Height = height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DropEvent
    {
        public uint Type;
        public uint Timestamp;
        public IntPtr File;
        public uint WindowId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyboardEvent
    {
        public uint Type;
        public uint Timestamp;
        public uint WindowId;
        public byte State;
        public byte Repeat;
        public byte Padding2;
        public byte Padding3;
        public Keysym Keysym;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Keysym
    {
        public int Scancode;
        public int Symbol;
        public ushort Modifiers;
        public uint Unused;
    }
}
