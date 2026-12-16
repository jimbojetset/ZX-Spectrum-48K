using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ZXSpectrum48K.Web;

public partial class GameLibrary : IDisposable
{
    private const string Mirror = "https://archive.org/download/World_of_Spectrum_June_2017_Mirror/" +
        "World%20of%20Spectrum%20June%202017%20Mirror.zip/World%20of%20Spectrum%20June%202017%20Mirror/sinclair/games/";
    private readonly HttpClient http = new() { MaxResponseContentBufferSize = App.MaxTapeSize, Timeout = TimeSpan.FromSeconds(25) };
    private CancellationTokenSource? session;
    private ElementReference dialog;
    private bool showCovers = true;
    private Game[]? games;
    private Game[] results = [];
    private Game? loading;
    private string query = "";
    private string? error;
    private int limit;

    [Inject] private IJSRuntime Js { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Parameter] public bool Disabled { get; set; }
    [Parameter] public bool Paused { get; set; }
    [Parameter] public EventCallback<(string Name, byte[] Bytes)> OnPlay { get; set; }

    private async Task Open()
    {
        error = null;
        session ??= new();
        var token = session.Token;
        await Js.InvokeVoidAsync("spectrum.openLibrary", dialog);
        if (games != null)
            return;

        try
        {
            byte[] data = await http.GetByteArrayAsync(Navigation.ToAbsoluteUri("games.json"), token);
            token.ThrowIfCancellationRequested();
            games = JsonSerializer.Deserialize(data, Catalogue.Default.GameArray)
                ?? throw new JsonException();
            Search();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (!token.IsCancellationRequested)
                error = "Couldn't open the catalogue. Check your connection and try again.";
        }
    }

    private async Task Close()
    {
        session?.Cancel();
        session?.Dispose();
        session = null;
        loading = null;
        await Js.InvokeVoidAsync("spectrum.closeLibrary", dialog, Paused);
    }

    private static string SearchKey(string title) =>
        new string(title.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private async Task QueryChanged()
    {
        if (games == null)
            return;

        Search();
        // Avoid fetching a fresh set of full-size inlays for every keystroke.
        showCovers = false;
        var matches = results;
        await Task.Delay(300);
        if (matches == results)
            showCovers = true;
    }

    private void Search()
    {
        if (games == null)
            return;

        error = null;
        limit = 10;
        string key = SearchKey(query);
        results = string.IsNullOrWhiteSpace(query)
            ? games.Where(g => g.Id is 4965 or 617 or 2259 or 4293).OrderByDescending(g => g.Id == 4965).ToArray()
            : games.Where(g => key.Length > 0 && g.Key.Contains(key, StringComparison.Ordinal))
                .OrderByDescending(g => g.Key == key)
                .ThenByDescending(g => g.Key.StartsWith(key, StringComparison.Ordinal)).ToArray();
    }

    private async Task Play(Game game)
    {
        if (session == null || loading != null)
            return;

        var token = session.Token;
        loading = game;
        error = null;
        foreach (string path in game.Tapes)
        {
            try
            {
                string url = Mirror + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
                byte[] bytes = await http.GetByteArrayAsync(url, token);
                token.ThrowIfCancellationRequested();
                var tape = ReadTape(path, bytes);
                await OnPlay.InvokeAsync(tape);
                await Close();
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException)
            {
                // The mirror can be missing a release or contain an unsupported TZX loader.
                if (token.IsCancellationRequested)
                    return;
            }
        }
        loading = null;
        error = $"Couldn't load {game.Title}. Try again or use Load tape with a local TAP or TZX.";
    }

    private static (string Name, byte[] Bytes) ReadTape(string path, byte[] data)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return (Path.GetFileName(path), data);

        using var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        // Many releases also contain a loading screen, 128K edition or later tape sides.
        var entry = archive.Entries
            .Where(e => Path.GetExtension(e.Name).ToLowerInvariant() is ".tap" or ".tzx"
                && !e.Name.Contains("128") && !e.Name.StartsWith("._", StringComparison.Ordinal))
            .OrderByDescending(e => e.Name.Contains("48"))
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (entry == null || entry.Length is <= 0 or > App.MaxTapeSize)
            throw new InvalidDataException("No compatible tape in the archive.");

        byte[] tape = new byte[entry.Length];
        using var stream = entry.Open();
        stream.ReadExactly(tape);
        if (stream.ReadByte() != -1)
            throw new InvalidDataException("Unexpected tape size.");
        return (entry.Name, tape);
    }

    public void Dispose()
    {
        session?.Cancel();
        session?.Dispose();
        http.Dispose();
    }

    internal sealed record Game(int Id, string Title, string Year, string Publisher, string Cover, string[] Tapes)
    {
        [JsonIgnore] public string Key { get; } = SearchKey(Title);
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Game[]))]
    internal partial class Catalogue : JsonSerializerContext;
}
