using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace ZXSpectrum48K.Web;

public partial class GameLibrary : IDisposable
{
    private const string Mirror = "https://archive.org/download/World_of_Spectrum_June_2017_Mirror/" +
        "World%20of%20Spectrum%20June%202017%20Mirror.zip/World%20of%20Spectrum%20June%202017%20Mirror/sinclair/games/";
    private readonly HttpClient http = new() { MaxResponseContentBufferSize = App.MaxTapeSize, Timeout = TimeSpan.FromSeconds(25) };
    private CancellationTokenSource? session, search;
    private Uri? api;
    private string year = "";
    private bool searching, offline;
    private int page;
    private bool more;
    private string? download;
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

    internal string? LoadingTitle => loading?.Title;

    private bool Featured => string.IsNullOrWhiteSpace(query) && year.Length == 0;
    private string Status => loading != null ? $"Fetching {loading.Title}…" :
        searching ? "Searching live catalogue…" :
        offline ? "Live search unavailable · Showing saved results" :
        Featured ? "Featured · Search by title or year" :
        results.Length == 1 ? "1 match" : $"{results.Length:N0} matches";

    protected override async Task OnInitializedAsync()
    {
        string? endpoint = await Js.InvokeAsync<string?>("spectrum.libraryApi");
        if (!string.IsNullOrWhiteSpace(endpoint))
            api = Navigation.ToAbsoluteUri(endpoint.TrimEnd('/') + "/");

        try
        {
            byte[] data = await http.GetByteArrayAsync(Navigation.ToAbsoluteUri("games.json"));
            games = JsonSerializer.Deserialize(data, Catalogue.Default.GameArray) ?? [];
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            // Live searches are still possible when the host has omitted the bundled snapshot.
            games = [];
        }
        Search();
    }

    private async Task Open()
    {
        error = null;
        session = new();
        await Js.InvokeVoidAsync("spectrum.openLibrary", dialog);
        if (!Featured)
            await QueryChanged();
    }

    private async Task Close()
    {
        search?.Cancel();
        searching = false;
        session?.Cancel();
        session?.Dispose();
        session = null;
        loading = null;
        await Js.InvokeVoidAsync("spectrum.closeLibrary", dialog, Paused);
    }

    private static string SearchKey(string title) =>
        new string(title.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    internal string LocalTapeTitle(string fileName)
    {
        string title = Path.GetFileNameWithoutExtension(fileName).Replace('_', ' ').Trim();
        if (games != null)
        {
            string key = SearchKey(title);
            string archive = "/" + fileName + ".zip";
            var matches = games.Where(game => game.Key == key ||
                game.Tapes.Any(path => path.EndsWith(archive, StringComparison.OrdinalIgnoreCase)))
                .Select(game => game.Title).Distinct().Take(2).ToArray();
            if (matches.Length == 1)
                return matches[0];
        }
        return title.Length > 0 ? title : fileName;
    }

    private Task QueryChanged() => FindGames(0);

    private async Task FindGames(int nextPage)
    {
        if (session == null)
            return;

        search?.Cancel();
        using var current = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        search = current;
        var token = current.Token;
        offline = false;
        searching = api != null && (SearchKey(query).Length >= 2 || year.Length > 0);
        if (nextPage == 0)
        {
            download = null;
            more = false;
            Search();
            showCovers = false;
        }
        try
        {
            // Avoid fetching full-size inlays and remote results on every keystroke.
            if (nextPage == 0)
                await Task.Delay(350, token);
            if (!searching)
                return;
            string path = $"search?q={Uri.EscapeDataString(query.Trim())}&year={year}&page={nextPage}";
            byte[] data = await http.GetByteArrayAsync(new Uri(api!, path), token);
            var live = JsonSerializer.Deserialize(data, Catalogue.Default.Matches);
            if (live?.Games == null || live.Unavailable == null)
                throw new JsonException();
            var manual = live.Games.FirstOrDefault(g => g.Manual);
            if (manual != null && !token.IsCancellationRequested)
            {
                await using var art = await Js.InvokeAsync<IJSObjectReference>("import", token,
                    Navigation.ToAbsoluteUri("zxart.mjs").ToString());
                string? link = await art.InvokeAsync<string?>("downloadLink", token, manual.Id, manual.Year);
                if (token.IsCancellationRequested)
                    return;
                if (link == null)
                    live = live with { Games = live.Games.Where(g => !g.Manual).ToArray() };
                else
                    download = link;
            }
            if (!token.IsCancellationRequested)
            {
                page = nextPage;
                more = live.More;
                Search(live, nextPage > 0);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or JSException)
        {
            if (!token.IsCancellationRequested)
                offline = true;
        }
        finally
        {
            if (search == current)
            {
                search = null;
                searching = false;
                showCovers = true;
            }
        }
    }

    private void Search(Matches? live = null, bool append = false)
    {
        if (games == null)
            return;

        error = null;
        limit = append ? results.Length + 10 : 10;
        string key = SearchKey(query);
        IEnumerable<Game> catalogue = append ? results : games;
        if (live != null)
        {
            var saved = catalogue.Where(g => !live.Unavailable.Contains(g.Id));
            catalogue = (append ? saved.Concat(live.Games) : live.Games.Concat(saved)).DistinctBy(g => g.Id);
        }
        results = Featured
            ? games.Where(g => g.Id is 4965 or 617 or 2259 or 4293).OrderByDescending(g => g.Id == 4965).ToArray()
            : catalogue.Where(g => (year.Length == 0 || year == g.Year)
                && (key.Length > 0 || year.Length > 0) && g.Key.Contains(key, StringComparison.Ordinal))
                .OrderByDescending(g => g.Key == key)
                .ThenByDescending(g => g.Key.StartsWith(key, StringComparison.Ordinal)).ToArray();
    }

    private async Task Play(Game game)
    {
        if (session == null || loading != null)
            return;

        var token = session.Token;
        search?.Cancel();
        loading = game;
        error = null;
        foreach (var (url, name) in Sources(game))
        {
            try
            {
                using var response = await http.GetAsync(url, token);
                if (response.StatusCode == System.Net.HttpStatusCode.Forbidden && name == null)
                    break;
                response.EnsureSuccessStatusCode();
                string path = name ?? Uri.UnescapeDataString(response.Headers.TryGetValues("X-Tape-Name", out var names)
                    ? names.First() : "");
                if (path.Length == 0)
                    continue;
                byte[] bytes = await response.Content.ReadAsByteArrayAsync(token);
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

    private async Task OpenDownload(Game game, IBrowserFile file)
    {
        if (session == null || loading != null)
            return;
        var token = session.Token;
        loading = game;
        error = null;
        try
        {
            await using var stream = file.OpenReadStream(App.MaxTapeSize, token);
            byte[] bytes = new byte[file.Size];
            await stream.ReadExactlyAsync(bytes, token);
            token.ThrowIfCancellationRequested();
            await OnPlay.InvokeAsync(ReadTape(file.Name, bytes));
            await Close();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JSException)
        {
            if (!token.IsCancellationRequested)
            {
                loading = null;
                error = "Choose a ZIP containing a 48K TAP or TZX, up to 16 MiB.";
            }
        }
    }

    private IEnumerable<(string Url, string? Name)> Sources(Game game)
    {
        const string pub = "/pub/sinclair/games/";
        for (int i = 0; i < game.Tapes.Length; i++)
        {
            string path = game.Tapes[i];
            if (path.StartsWith("art/"))
                break;
            if (api != null)
                yield return ($"{api}tape/{game.Id}/{i}", null);
            if (path.StartsWith("/zxdb/"))
                continue;
            if (path.StartsWith(pub))
                path = path[pub.Length..];
            yield return (Mirror + string.Join("/", path.Split('/').Select(Uri.EscapeDataString)), path);
        }
        if (api != null)
            yield return ($"{api}tape/{game.Id}/art", null);
    }

    private static (string Name, byte[] Bytes) ReadTape(string path, byte[] data)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".zip" or ".tap" or ".tzx"))
            throw new InvalidDataException("Unsupported tape format.");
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
        [JsonIgnore] public bool Manual => Tapes is ["manual"];
    }

    internal sealed record Matches(Game[] Games, HashSet<int> Unavailable, bool More);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Matches))]
    [JsonSerializable(typeof(Game[]))]
    internal partial class Catalogue : JsonSerializerContext;
}
