using System.Globalization;
using System.Text;

namespace Gtnh;

// server.properties uses java.util.Properties syntax. Keep the original physical
// lines so replacing level-name never edits part of an unrelated continued value.
internal static class ServerProperties
{
    private readonly record struct Entry(int Start,int End,string Key,string Value);
    private static bool Space(char c) => c is ' ' or '\t' or '\f';

    private static string Decode(string text)
    {
        if (!text.Contains('\\')) return text;
        var result=new StringBuilder();
        for (int i=0;i<text.Length;i++)
        {
            if (text[i]!='\\') { result.Append(text[i]); continue; }
            if (++i==text.Length) break;
            if (text[i]=='u')
            {
                if (i+4>=text.Length || !ushort.TryParse(text.AsSpan(i+1,4),NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,out var code))
                    throw new InvalidDataException("server.properties 中的 Unicode 转义不完整，请核对世界名与服务器配置。");
                result.Append((char)code);
                i+=4;
            }
            else result.Append(text[i] switch { 'n'=>'\n','r'=>'\r','t'=>'\t','f'=>'\f', var c=>c });
        }
        return result.ToString();
    }

    private static IEnumerable<Entry> Parse(string[] lines)
    {
        for (int i=0;i<lines.Length;i++)
        {
            int start=i;
            var line=lines[i].TrimStart(' ','\t','\f');
            if (line.Length==0 || line[0] is '#' or '!') continue;
            var logical=new StringBuilder();
            while (true)
            {
                int tail=line.Length;
                while (tail>0 && line[tail-1]=='\\') tail--;
                if ((line.Length-tail)%2==0) { logical.Append(line);break; }
                logical.Append(line,0,line.Length-1);
                if (i+1>=lines.Length) break;
                line=lines[++i].TrimStart(' ','\t','\f');
            }
            var text=logical.ToString();
            int end=0;
            while (end<text.Length && !Space(text[end]) && text[end] is not (':' or '='))
            {
                if (text[end]=='\\' && end+1<text.Length) end++;
                end++;
            }
            int value=end;
            while (value<text.Length && Space(text[value])) value++;
            if (value<text.Length && text[value] is ':' or '=') value++;
            while (value<text.Length && Space(text[value])) value++;
            yield return new(start,i,Decode(text[..end]),Decode(text[value..]));
        }
    }

    private static string[] Lines(string text) => text.Replace("\r\n","\n").Replace('\r','\n').Split('\n');

    public static string? World(string text) =>
        Parse(Lines(text)).Where(e=>e.Key=="level-name").Select(e=>e.Value).LastOrDefault();

    public static string Rewrite(string text,string? world,string? previousVersion,string nextVersion)
    {
        var lines=Lines(text);
        var output=lines.ToList();
        var entries=Parse(lines).ToArray();
        foreach (var e in entries.Reverse())
        {
            if (world!=null && e.Key=="level-name") output.RemoveRange(e.Start,e.End-e.Start+1);
            else if (previousVersion!=null && e.Key=="motd" &&
                     (e.Value=="GT:New Horizons "+previousVersion || e.Value=="GT: New Horizons "+previousVersion))
            {
                output.RemoveRange(e.Start,e.End-e.Start+1);
                output.Insert(e.Start,"motd=GT:New Horizons "+nextVersion);
            }
        }
        if (world!=null)
        {
            string escaped=string.Concat(world.Select(c=>c>126 || c is ' ' or '\\' ? "\\u"+((int)c).ToString("X4") : c.ToString()));
            // Prepend so a trailing continuation elsewhere cannot swallow this setting.
            output.Insert(0,"level-name="+escaped);
        }
        return string.Join(text.Contains("\r\n")?"\r\n":"\n",output);
    }
}
