using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Gtnh;

public sealed record Release(string Version, bool Stable, string Date, int MaxJava, string? Changelog, Package[] Packages)
{
    public Package Resolve(Side side, JavaKind java) =>
        Packages.SingleOrDefault(a => a.Side == side && a.Java == java)
        ?? throw new InvalidDataException($"版本 {Version} 没有对应的{Format.SideName(side)} Java 包，请调整版本或 Java 选项。");
}

public sealed record Catalog(Release[] Releases, string Source, DateTime? Checked, bool Offline, string? Warning)
{
    public Release Choose(string? version, IEnumerable<(Side Side, JavaKind Java)> requested)
    {
        var kinds = requested.Distinct().ToArray();
        if (kinds.Length == 0) throw new InvalidOperationException("至少选择客户端或服务端。");
        bool auto = string.IsNullOrWhiteSpace(version);
        return Releases.FirstOrDefault(r => (auto ? r.Stable : Format.Names.Equals(r.Version, version))
            && kinds.All(k => r.Packages.Any(p => p.Side == k.Side && p.Java == k.Java)))
            ?? throw new InvalidDataException("所选版本没有匹配的完整安装包，请重新检查更新或切换 Java 版本。");
    }
}

public sealed class CatalogService(HttpClient http, AppStorage storage)
{
    public const string Official = "https://downloads.gtnewhorizons.com/versions.json";
    public const string Github = "https://api.github.com/repos/GTNewHorizons/GTNewHorizons.github.io/contents/public/versions.json";
    public const string DownloadPage = "https://www.gtnewhorizons.com/downloads/";
    public const string GithubSite = "https://github.com/GTNewHorizons/GTNewHorizons.github.io/blob/master/public/versions.json";
    public const string VersionPattern = @"\d{1,3}\.\d{1,3}\.\d{1,3}(?:-(?:beta|rc)-?\d{1,3})?";
    private static readonly Regex Published = new("^" + VersionPattern + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ChangeLink = new(@"https://github\.com/GTNewHorizons/DreamAssemblerXXL/blob/[A-Za-z0-9_./%\-]+\.md");
    public static HttpClient CreateClient()
    {
        var http = new HttpClient(new SocketsHttpHandler {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(16),
            PooledConnectionLifetime = TimeSpan.FromMinutes(6),
            AutomaticDecompression = DecompressionMethods.None
        }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GTNH-Updater/"+typeof(CatalogService).Assembly.GetName().Version!.ToString(3)+" (Windows)");
        return http;
    }

    public static Version? Number(string version) => Version.TryParse(version.Split('-')[0], out var x) ? x : null;
    static int Suffix(string version)
    {
        if (!version.Contains('-')) return 3000;
        var match = Regex.Match(version, @"(\d+)$");
        return (version.Contains("-rc", StringComparison.OrdinalIgnoreCase) ? 2000 : 1000)
               + (match.Success && int.TryParse(match.Value, out var n) ? Math.Min(n, 999) : 0);
    }
    public static int Compare(string left, string right)
    {
        int c = Comparer<Version>.Default.Compare(Number(left), Number(right));
        return c == 0 ? Suffix(left).CompareTo(Suffix(right)) : c;
    }

    private static string Value(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString()! : "";

    public static bool Trusted(Package p)
    {
        if (!Published.IsMatch(p.Version) || !Uri.TryCreate(p.Url, UriKind.Absolute, out var u)
            || u.Scheme != "https" || u.Host != "downloads.gtnewhorizons.com" || !u.IsDefaultPort
            || u.UserInfo != "" || u.Fragment != "" || u.Query != "" || p.Java == JavaKind.Auto) return false;
        string folder = p.Side == Side.Client ? "Multi_mc_downloads" : "ServerPacks";
        string type = p.Side == Side.Client ? "" : "Server_";
        string java = p.Java == JavaKind.Legacy ? "8" : @"17(?:-\d{2})?";
        return Regex.IsMatch(u.AbsolutePath, $"^/{folder}/(?:betas/)?GT_New_Horizons_{Regex.Escape(p.Version)}_{type}Java_{java}\\.zip$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static Release[] Parse(string content)
    {
        using var doc = JsonDocument.Parse(content, new() { AllowTrailingCommas = true });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("无法识别官方版本清单。");
        var all = new Dictionary<string, Release>(Format.Names);
        foreach (var entry in doc.RootElement.EnumerateObject())
        {
            var (id, v) = (entry.Name, entry.Value);
            if (!Published.IsMatch(id) || v.ValueKind != JsonValueKind.Object) continue;
            var title = Value(v, "title");
            var stable = !id.Contains('-') && title.Equals("Stable release", StringComparison.OrdinalIgnoreCase);
            if (!stable && !title.Equals("Beta release", StringComparison.OrdinalIgnoreCase)) continue;
            var packages = new List<Package>();
            foreach (var side in new[] {Side.Client, Side.Server})
            {
                if (!v.TryGetProperty(side == Side.Client ? "mmc" : "server", out var section)) continue;
                foreach (var java in new[]{JavaKind.Modern, JavaKind.Legacy})
                {
                    var package = new Package(side, java, id, Value(section, java == JavaKind.Modern ? "java17_2XUrl" : "java8Url"));
                    if (Trusted(package)) packages.Add(package);
                }
            }
            if (packages.Count == 0) continue;
            int max = v.TryGetProperty("maxJavaVersion", out var j) && j.ValueKind == JsonValueKind.Number && j.TryGetInt32(out int n) ? n : 0;
            var date = DateTime.TryParseExact(Value(v, "releaseDate"), "yyyy/MM/dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd") : "";
            var link = ChangeLink.Match(Value(v, "description"));
            all[id] = new Release(id, stable, date, max, link.Success ? link.Value : null, packages.ToArray());
        }
        if (!all.Values.Any(x => x.Stable)) throw new InvalidDataException("清单中没有可识别的 GTNH 稳定版。");
        return all.Values.OrderByDescending(x => x.Version, Comparer<string>.Create(Compare)).ToArray();
    }

    public Catalog Local(string? reason = null)
    {
        try
        {
            if (File.Exists(storage.Catalog))
                return new(Parse(File.ReadAllText(storage.Catalog)), "本地缓存", File.GetLastWriteTime(storage.Catalog), true, reason);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException) { }
        using var stream = typeof(CatalogService).Assembly.GetManifestResourceStream("Gtnh.versions.json")!;
        using var reader = new StreamReader(stream);
        return new(Parse(reader.ReadToEnd()), "内置清单", null, true, reason);
    }

    public async Task<Catalog> Refresh(CancellationToken token,WorkPace? pace=null)
    {
        var errors = new List<string>();
        foreach (var endpoint in new[] { Official, Github })
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                if (endpoint == Github) request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024).WaitAsync(timeout.Token);
                var raw = await response.Content.ReadAsStringAsync(timeout.Token);
                var releases = Parse(raw);
                string? warning = null;
                try
                {
                    pace??=new WorkPace();
                    bool same=false;
                    pace.RunIo(()=>same=File.Exists(storage.Catalog) && File.ReadAllText(storage.Catalog)==raw,token);
                    if(!same)pace.RunIo(()=>AppStorage.Write(storage.Catalog,raw),token);
                }
                catch (SlowStorageException) { throw; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warning = "清单已更新，但未能写入本地缓存。"; }
                return new(releases, endpoint == Official ? "GTNH 官网" : "官方 GitHub", DateTime.Now, false, warning);
            }
            catch (SlowStorageException) { throw; }
            catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or OperationCanceledException or JsonException)
            {
                token.ThrowIfCancellationRequested();
                errors.Add(e is OperationCanceledException ? "连接超时" : e.Message);
            }
        }
        return Local("无法获取在线清单，当前版本可能已经过时。" + string.Join(" / ", errors));
    }
}
