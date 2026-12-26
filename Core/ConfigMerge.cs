using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gtnh;

public static class ConfigMerge
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex VersionKeys = new(@"^(?:[BIDS]:)?(?:version|config[-_ ]?version|modpackversion|lastversion|lastcheck|lastupdated)$",RegexOptions.IgnoreCase);
    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Replace('\r','\n').Split('\n');
    private static string Newline(string text) => text.Contains("\r\n") ? "\r\n" : "\n";
    private record Setting(int Index, string Id, string Value, string Prefix);

    // Track Forge's nested categories, INI sections and NEI's separate opening brace.
    // Lists, version stamps and unrecognized constructs remain the pack author's values.
    private static IEnumerable<Setting> Parse(string[] lines)
    {
        var stack = new List<string>();
        string pending = "";
        bool list = false;
        for (int index=0; index<lines.Length; index++)
        {
            var raw = lines[index];
            var line = raw.Trim();
            if (list) { if (line == ">") list=false; continue; }
            if (line.Length == 0 || line[0] is '#' or ';' or '!' or '~' || line.StartsWith("//")) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { stack.Clear(); stack.Add(line[1..^1].Trim()); continue; }
            if (line.EndsWith('<') && !line.Contains('=')) { list = true; continue; }
            if (line == "}") { if(stack.Count>0) stack.RemoveAt(stack.Count-1); pending=""; continue; }
            int equal = raw.IndexOf('=');
            if (equal < 0 && line.EndsWith('{'))
            {
                var name = (line=="{" ? pending : line[..^1]).Trim().Trim('"');
                stack.Add(name);
                pending="";
                continue;
            }
            if (equal < 1) { pending=line; continue; }
            string key = raw[..equal].Trim();
            if (key.Length == 0 || VersionKeys.IsMatch(key)) continue;
            int first = equal+1;
            while (first<raw.Length && char.IsWhiteSpace(raw[first])) first++;
            string value = raw[first..].TrimEnd();
            string id = string.Join('\u001f',stack) + '\u001e' + key;
            yield return new(index,id,value,raw[..first]);
        }
    }

    private static Dictionary<string, string> Single(IEnumerable<Setting> settings)
        => settings.GroupBy(s=>s.Id,StringComparer.Ordinal).Where(g=>g.Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First().Value,StringComparer.Ordinal);

    public static string Scalars(string original, string target, string? baseline, out int changed)
    {
        var before = Single(Parse(Lines(original)));
        var stock = baseline == null ? null : Single(Parse(Lines(baseline)));
        var lines = Lines(target);
        var found = Parse(lines).ToArray();
        var unique = Single(found);
        changed = 0;
        foreach (var setting in found)
        {
            if (!unique.ContainsKey(setting.Id) || !before.TryGetValue(setting.Id,out var old) || old == setting.Value) continue;
            if (stock != null && stock.TryGetValue(setting.Id,out var prior) && old == prior) continue;
            var type = setting.Id[(setting.Id.LastIndexOf('\u001e')+1)..];
            if (type.StartsWith("B:", StringComparison.Ordinal) && !bool.TryParse(old,out _)) continue;
            if (type.StartsWith("I:", StringComparison.Ordinal) && !long.TryParse(old,out _)) continue;
            lines[setting.Index]=setting.Prefix+old;
            changed++;
        }
        return string.Join(Newline(target),lines);
    }

    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas=true, CommentHandling=JsonCommentHandling.Skip };
    public static string JsonSettings(string original, string target, string? baseline, out int changed)
    {
        if (JsonNode.Parse(original,documentOptions:ReadOptions) is not JsonObject old ||
            JsonNode.Parse(target,documentOptions:ReadOptions) is not JsonObject fresh)
            throw new JsonException("配置根节点不是对象。");
        var stock = baseline == null ? null : JsonNode.Parse(baseline,documentOptions:ReadOptions) as JsonObject;
        int count = 0;
        void Apply(JsonObject from, JsonObject to, JsonObject? prior)
        {
            foreach (var (key,value) in from)
            {
                if (VersionKeys.IsMatch(key) || value == null || !to.TryGetPropertyValue(key,out var dest) || dest == null) continue;
                if (value is JsonObject obj && dest is JsonObject sub) { Apply(obj,sub,prior?[key] as JsonObject); continue; }
                if (value is not JsonValue || dest is not JsonValue || JsonNode.DeepEquals(value,dest) || JsonNode.DeepEquals(value,prior?[key])) continue;
                var kind = value.GetValueKind();
                var targetKind = dest.GetValueKind();
                if (kind != targetKind && !(kind is JsonValueKind.False or JsonValueKind.True && targetKind is JsonValueKind.False or JsonValueKind.True)) continue;
                to[key] = value.DeepClone();
                count++;
            }
        }
        Apply(old,fresh,stock);
        changed = count;
        if (count == 0) return target;
        string prefix = string.Join(Newline(target),Lines(target).TakeWhile(l=>l.TrimStart().StartsWith("//") || l.Trim().Length==0));
        return (prefix.Length==0?"":prefix+Newline(target)) + fresh.ToJsonString(new JsonSerializerOptions{WriteIndented=true}) + Newline(target);
    }

    public static int MergeFile(TransferFile item,string destination,PackArchive? baseline,List<string> notes)
    {
        if (!File.Exists(destination))
        {
            File.Copy(item.Source,destination,false);
            return 1;
        }
        try
        {
            if (item.Bytes > 4*1024*1024 || new FileInfo(destination).Length > 4*1024*1024)
                throw new InvalidDataException("文件超出配置合并大小限制。");
            string original = File.ReadAllText(item.Source,Utf8), target = File.ReadAllText(destination,Utf8);
            var stock = baseline?.ReadConfig(item.Relative);
            int count;
            bool json = item.Relative.EndsWith(".json",StringComparison.OrdinalIgnoreCase)
                     || item.Relative.EndsWith(".config",StringComparison.OrdinalIgnoreCase) && target.Contains('{');
            string result = json ? JsonSettings(original,target,stock,out count) : Scalars(original,target,stock,out count);
            if (count>0) File.WriteAllText(destination,result,Utf8);
            return count;
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException or InvalidDataException or ArgumentException)
        {
            notes.Add($"保留新版配置（格式无法合并）：{item.Relative}");
            return 0;
        }
    }

    public static string Vanilla(string original,string target,IEnumerable<string> groups)
    {
        var selected = groups.ToHashSet(Format.Names);
        static string Key(string line) => line.Split(':',2)[0].Trim();
        bool Include(string key)
        {
            if (key.Length==0 || key.Equals("lastServer",StringComparison.OrdinalIgnoreCase)) return false;
            if (key.StartsWith("key_",StringComparison.OrdinalIgnoreCase) || key.StartsWith("keyModifier",StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("keyMod_", StringComparison.OrdinalIgnoreCase)) return selected.Contains("keys");
            if (key is "resourcePacks" or "incompatibleResourcePacks") return selected.Contains("resources");
            return selected.Contains("game");
        }
        var preserved = Lines(original).Where(l=>l.Contains(':') && Include(Key(l))).GroupBy(Key)
            .ToDictionary(g=>g.Key,g=>g.Last());
        var output = new List<string>();
        foreach (var line in Lines(target))
        {
            if (line.Length==0) continue;
            output.Add(preserved.Remove(Key(line),out var value) ? value : line);
        }
        output.AddRange(preserved.Values);
        return string.Join(Newline(target),output) + Newline(target);
    }

    public static void Launcher(SidePlan side,string stage)
    {
        string cfg = Path.Combine(stage,"instance.cfg");
        var options = new Dictionary<string,string>(Format.Names) { ["name"] = Path.GetFileName(side.Destination) };
        var launcher = side.Files.SingleOrDefault(f=>f.Action==FileAction.Launcher);
        if (launcher != null)
        {
            var allowed = new HashSet<string>(["OverrideMemory","MinMemAlloc","MaxMemAlloc","PermGen","OverrideWindow",
                "MinecraftWinWidth","MinecraftWinHeight","LaunchMaximized","OverrideConsole","ShowConsole","AutoCloseConsole"],Format.Names);
            if (side.Source.Java == side.Package.Java)
                allowed.UnionWith(["OverrideJavaLocation","JavaPath","AutomaticJava"]);
            foreach (var line in File.ReadLines(launcher.Source))
            {
                var parts=line.Split('=',2);
                if(parts.Length==2 && allowed.Contains(parts[0].Trim())) options[parts[0].Trim()] = parts[1];
            }
        }
        var text = File.ReadAllText(cfg);
        var lines = Lines(text).ToList();
        int sectionEnd = lines.FindIndex(l=>l.StartsWith('[') && !l.Equals("[General]",StringComparison.OrdinalIgnoreCase));
        if (sectionEnd<0) sectionEnd = lines.Count;
        for(int i=0;i<sectionEnd;i++)
        {
            var key=lines[i].Split('=',2)[0].Trim();
            if(options.Remove(key,out var v)) lines[i]=key+"="+v;
        }
        lines.InsertRange(sectionEnd,options.Select(pair=>pair.Key+"="+pair.Value));
        File.WriteAllText(cfg,string.Join(Newline(text),lines),Utf8);
    }

    public static void Properties(SidePlan side,string stage)
    {
        var path=Path.Combine(stage,"server.properties");
        string text = File.Exists(path) ? File.ReadAllText(path,Encoding.Latin1) : "";
        var lines = Lines(text).ToList();
        if (side.Target.Groups.Contains("world") && !side.Target.Groups.Contains("properties"))
        {
            var world = side.Source.World!;
            var escaped = string.Concat(world.Select(c=>c>126 || c==' ' ? "\\u"+((int)c).ToString("X4") : c.ToString()));
            lines.RemoveAll(l=>Regex.IsMatch(l,@"^\s*level-name(?:\s|=|:)"));
            lines.Add("level-name="+escaped);
        }
        if (side.Target.Groups.Contains("properties"))
        {
            for (int i=0;i<lines.Count;i++)
            {
                if (Regex.IsMatch(lines[i],@"^motd=GT:\s*New Horizons\s+"+Regex.Escape(side.Source.Version)+"$",RegexOptions.IgnoreCase))
                    lines[i]="motd=GT:New Horizons "+side.Package.Version;
            }
        }
        string result = string.Join(Newline(text),lines);
        if (result != text) File.WriteAllText(path,result,Encoding.Latin1);
        if (side.Target.Groups.Contains("world") && !Format.Names.Equals(Instances.WorldName(stage),side.Source.World))
            throw new InvalidDataException("服务器配置未指向迁移的世界，已停止发布。");
    }

    public static void LocalConfig(SidePlan side, string game, string from,string to)
    {
        // Default Configs restores this journal once via the pack's modpack-update marker.
        // Omit files already merged here, so the first launch cannot undo a user choice.
        var rules = Path.Combine(game,"config","localconfig.txt");
        if (!File.Exists(rules) || !File.Exists(Path.Combine(game,"config","modpack-update"))) return;
        var handled = side.Files.Where(f=>f.Action == FileAction.Config).Select(f=>f.Relative).ToHashSet(Format.Names);
        var preferences = Choices.Client.First(c=>c.Key=="prefs").Paths;
        handled.UnionWith(preferences);
        if (!side.Target.Groups.Contains("servers")) handled.Add("config/defaultserverlist.cfg");
        static string Name(string line)
        {
            var m=Regex.Match(line,@"^(?:\[([^\]]+)\]|([^/!#]+))/");
            return !m.Success ? "" : "config/"+(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        }
        var allow = File.ReadLines(rules).Select(Name).Where(n=>n.Length>0).ToHashSet(Format.Names);
        var lines = File.ReadLines(from).Where(l=>{
            string key = Name(l);
            return allow.Contains(key) && !handled.Contains(key) && Choices.IsConfig(key) &&
                   File.Exists(Paths.Under(game,key));
        }).ToArray();
        if (lines.Length>0) File.WriteAllLines(to,lines,Utf8);
    }
}
