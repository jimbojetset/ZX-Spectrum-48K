using System.Globalization;
using ZXSpectrum48K.Host;
using ZXSpectrum48K.Spectrum;
using ZXSpectrum48K.Test;

if (args.Contains("--help"))
{
    Console.WriteLine("Usage: dotnet run -- [--rom path] [--tape file.tap|file.tzx | --fastTape file.tap|file.tzx] [--joystick kempston|sinclair1|sinclair2] [--scale 1-6] [--zoom 1.0-2.0] [--late-ula] [--self-test]");
    return 0;
}

if (args.Contains("--self-test"))
    return SpectrumSelfTest.Run();

string romPath = GetOption(args, "--rom") ?? Path.Combine("ROMs", "48.rom");
if (!File.Exists(romPath))
{
    Console.Error.WriteLine($"ZX Spectrum ROM not found: {Path.GetFullPath(romPath)}");
    Console.Error.WriteLine("Supply a 16 KiB Spectrum 48K ROM with --rom <path>.");
    return 1;
}

int scale = 2;
string? scaleValue = GetOption(args, "--scale");
if (scaleValue is not null && (!int.TryParse(scaleValue, out scale) || scale is < 1 or > 6))
{
    Console.Error.WriteLine("--scale must be a number from 1 to 6.");
    return 1;
}

string? zoomValue = GetOption(args, "--zoom");
if (args.Contains("--zoom"))
{
    if (zoomValue is null ||
        !double.TryParse(zoomValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double zoom) ||
        zoom is < 1.0 or > 2.0)
    {
        Console.Error.WriteLine("--zoom must be a number from 1.0 to 2.0.");
        return 1;
    }

    SdlHost.DefaultGameViewportZoom = zoom;
}

SpectrumJoystick joystick = SpectrumJoystick.None;
string? joystickValue = GetOption(args, "--joystick");
if (args.Contains("--joystick"))
{
    joystick = joystickValue?.ToLowerInvariant() switch
    {
        "kempston" => SpectrumJoystick.Kempston,
        "sinclair1" => SpectrumJoystick.Sinclair1,
        "sinclair2" => SpectrumJoystick.Sinclair2,
        _ => SpectrumJoystick.None
    };
    if (joystick == SpectrumJoystick.None)
    {
        Console.Error.WriteLine("--joystick must be kempston, sinclair1 or sinclair2.");
        return 1;
    }
}

try
{
    var spectrum = new Spectrum48K(File.ReadAllBytes(romPath), lateUlaTiming: args.Contains("--late-ula"));
    spectrum.Bus.Joystick = joystick;
    bool fastTape = args.Contains("--fastTape");
    if (args.Contains("--tape") && fastTape)
    {
        Console.Error.WriteLine("Choose either --tape or --fastTape, not both.");
        return 1;
    }

    string? tapeOption = fastTape ? "--fastTape" : args.Contains("--tape") ? "--tape" : null;
    if (tapeOption is not null)
    {
        string? tapePath = GetOption(args, tapeOption);
        if (tapePath is null || tapePath.StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"{tapeOption} requires the path to a .tap or .tzx file.");
            return 1;
        }

        spectrum.Bus.Tape.Mount(tapePath);
    }

    using var host = new SdlHost(spectrum, scale, fastTape);
    host.Run();
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static string? GetOption(string[] arguments, string name)
{
    int index = Array.IndexOf(arguments, name);
    return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
}
