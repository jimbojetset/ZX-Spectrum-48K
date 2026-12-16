# ZX Spectrum 48K

[Run ZX Spectrum 48K in your browser](https://jimbojetset.github.io/ZX-Spectrum-48K/)

A cycle-timed ZX Spectrum 48K emulator built around the existing Z80 core in `CPU/`.

Implemented so far:

- 16 KiB ROM and 48 KiB RAM memory map
- 50 Hz ULA interrupt, contended Z80 bus cycles and floating-bus reads
- 256 x 192 bitmap and attribute fetches timed within each scanline, with bright, flash and timed border colours
- Spectrum keyboard matrix, including cursor and backspace combinations
- Kempston, Sinclair 1 and Sinclair 2 joystick interfaces
- EAR/MIC beeper output at 44.1 kHz
- SDL2 window, keyboard, audio and frame pacing
- Blazor WebAssembly browser app with touch keyboard and tape controls

## Run in a browser

To run locally, use the .NET 10 SDK and put the default 16 KiB ROM at `ROMs/48.rom` before building.
The web project embeds this file in the app. Like the SDL version, it uses the original
bezel and keyboard images in `Assets/`. The ROM stays outside Git.

```sh
dotnet run --project "Web/ZX Spectrum 48K Web.csproj"
```

Open the local URL printed by the server. The emulator runs entirely in the browser.
Selected files stay on your device. Click, tap or press a key to enable audio.

- **Pause** freezes the machine and tape. **Reset** power cycles the machine and ejects
  the tape. **Keyboard** shows or hides the rubber keyboard.
- **Load tape** mounts a TAP or TZX file up to 16 MiB. Enter `LOAD ""` at the Spectrum
  prompt, then press **Play**. **Stop** preserves the tape position. **Rewind** returns
  to the start and **Eject** removes the tape. On a TZX with stop markers, the counter
  shows the current recording's tape time. Press **Play** after a marker to start the next one.
- To type `LOAD ""`, press **J**, hold **Symbol Shift** (right Shift) while pressing
  **P** twice, then release Shift and press **Enter**. You can also tap a rubber Shift key
  before each **P** to latch it for one keystroke.
- **Fast Load** is off by default. Switch it on before entering `LOAD ""` to let
  the ROM loader take standard blocks automatically. Custom loaders use accelerated playback,
  so the counter can advance much faster than wall time. The switch stays disabled
  during accelerated playback and becomes available again when the tape stops.
  Pressing **Play** at normal speed locks Fast Load until you press **Stop**, load
  another tape or reset the emulator.
- **Load ROM** boots an alternate 16 KiB ROM. Reloading the page restores the bundled ROM.
- **Joystick** defaults to None. Select Kempston, Sinclair 1 or Sinclair 2 to use
  the arrow keys for movement and Space for fire.

The local preview runs with WebAssembly debugging off for faster Z80 emulation.
Use `dotnet run --project Web -p:WasmDebugLevel=1 -p:Optimize=false` to debug the browser code.

To build for static hosting, run `dotnet publish Web -c Release` and serve the contents
of `Web/bin/Release/net10.0/publish/wwwroot/` over HTTP or HTTPS. Anyone with access
to the hosted app receives the embedded ROM.

### GitHub Pages

The [deployment workflow](.github/workflows/deploy.yml) publishes the Web project
on every push to `main`. You can also run it manually from the Actions tab.
The build downloads the [48K ROM from SkoolKit](https://github.com/skoolkid/skoolkit/blob/34b8612244f318e89c701615741de107e3548b88/skoolkit/resources/48.rom)
and verifies its SHA-256 checksum before embedding it. No tapes are bundled.

## Run with SDL

From the project folder, `dotnet run` loads `ROMs/48.rom` by default.
To use a different 16 KiB ROM, pass its path with `--rom`.
The default models the early ULA timing. Pass `--late-ula` to model a 48K whose display fetches,
contention and border timing occur one T-state later relative to the interrupt.

```sh
dotnet run -- --rom /path/to/48.rom
```

The CRT filter renders at 704 × 592 to keep thin strokes clear along the curved screen.
The viewport defaults to 1.05× zoom. Use `--zoom 1.0` for the full border or choose a value up to 2.0.

```sh
dotnet run -- --zoom 1.2
```

SDL2 and SDL2_image must be installed. On macOS with Homebrew:

```sh
brew install sdl2 sdl2_image
```

Use the PC keyboard normally. Left Shift is Caps Shift, Right Shift is Symbol Shift, the cursor
keys produce Caps Shift+5/6/7/8, Backspace produces Caps Shift+0, F12 resets, and Escape exits.
Pressed Spectrum keys darken on the rubber keyboard. Click a key to press it, or click either
on-screen Shift key to latch it for the next clicked key. Press **Ctrl+K** to hide or show the keyboard.

Press **Ctrl+P** to pause or resume the emulator. **Ctrl+S** saves the current game picture, including
the Spectrum's own border, as a 352 × 296 PNG in `Screenshots/` under the folder you launched from.
It works while paused and captures the raster before the CRT effects, bezel and keyboard are drawn.
**Ctrl+R** clears RAM, ejects the tape, and cold-boots to the Sinclair prompt. **F12** resets the Spectrum
and rewinds the mounted tape.

To emulate a joystick, select its interface at startup:

```sh
dotnet run -- --joystick kempston
dotnet run -- --joystick sinclair1
dotnet run -- --joystick sinclair2
```

The arrow keys move the joystick and Space is fire. Space continues to produce the Spectrum SPACE
key at the same time. Without `--joystick`, the arrow keys retain their normal Spectrum cursor-key mappings.

## Load a tape

Drop a `.tap` or `.tzx` file onto the emulator window, or mount it at startup.

```sh
dotnet run -- --tape "/path/to/program.tap"
```

For testing, `--fastTape` loads standard TAP and TZX data blocks directly when software calls the ROM tape routine:

```sh
dotnet run -- --fastTape "Tapes/HOBBIT12.TAP"
```

These standard ROM loads complete almost instantly. Turbo TZX blocks and software using a custom loader fall back
to accelerated pulse playback, with display and audio output skipped until playback pauses or finishes. Fast mode
starts the tape automatically when it detects a custom loader repeatedly reading the EAR input.

1. At the BASIC prompt, enter `LOAD ""`. Press **J** for the `LOAD` keyword, then hold **Right Shift**
   and press **P** twice for the quotes. Press **Enter**.
2. With `--tape`, press **F6** to start playback. A tape mounted with `--fastTape` starts automatically for
   standard ROM loads and detected custom loaders; use F6 if an unusual loader is not detected.
   **F6** also pauses or resumes playback, **F7** rewinds, and **F12** resets the Spectrum and rewinds the tape.

The tape monitor plays the same pulses the ROM receives, including the pilot tone and data screech.
Playback runs at tape speed. TZX support covers standard and turbo
data, pure tones, pulse sequences, pure data, direct recordings and pause/stop blocks.
Unsupported TZX blocks are reported when mounting the file.

Run the dependency-free core checks with:

```sh
dotnet run -- --self-test
```
