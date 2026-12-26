using System.Diagnostics;

namespace Gtnh;

public sealed record LauncherInfo(string Name,string Exe,string DataRoot,string InstanceRoot,string Version,
    bool Automatic,bool Connected,string? Icon=null)
{
    public bool SupportsInstances => Path.GetFileName(Exe).ToLowerInvariant() is "prismlauncher.exe" or "multimc.exe" or "polymc.exe";
}

public static class Launcher
{
    public static LauncherInfo Resolve(string executable,string roaming,string dataOverride="",bool automatic=true)
    {
        string full = Paths.Full(executable);
        var dir = Path.GetDirectoryName(full)!;
        var kind = Path.GetFileName(full).ToLowerInvariant() switch {
            "prismlauncher.exe"=>"PrismLauncher",
            "multimc.exe"=>"MultiMC",
            "polymc.exe"=>"PolyMC",
            _ when !automatic && full.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)=>"",
            _=>throw new InvalidDataException("请选择启动器的可执行文件。")
        };
        if (kind=="") return new(Path.GetFileNameWithoutExtension(full),full,dir,"","",false,File.Exists(full));
        var config = kind.ToLowerInvariant()+".cfg";
        string data = !string.IsNullOrWhiteSpace(dataOverride) ? Paths.Full(dataOverride)
            : File.Exists(Path.Combine(dir,config)) ? dir : Path.Combine(roaming,kind);
        string setting = Instances.Setting(Path.Combine(data,config),"InstanceDir");
        var library = setting.Length>0 ? Path.GetFullPath(setting.Replace(@"\\",@"\"),data) : Path.Combine(data,"instances");
        library=Paths.Full(library);
        bool installed=File.Exists(full);
        var version=installed ? FileVersionInfo.GetVersionInfo(full).ProductVersion??"" : "";
        if (version.EndsWith(".0") && version.Count(c=>c=='.')==3) version=version[..^2];
        return new(kind=="PrismLauncher"?"Prism Launcher":kind,full,data,library,version,automatic,installed && Directory.Exists(data));
    }

    public static ProcessStartInfo Command(LauncherInfo info,string? instance = null)
    {
        if (!info.Connected || !File.Exists(info.Exe)) throw new FileNotFoundException("未找到启动器，请在设置中选择 Prism Launcher。");
        var current=Resolve(info.Exe,info.DataRoot,info.DataRoot,info.Automatic);
        if (!Format.Names.Equals(current.InstanceRoot,info.InstanceRoot)) throw new IOException("启动器的实例目录已变化，请重新检测启动器。");
        var psi=new ProcessStartInfo(info.Exe) { WorkingDirectory=Path.GetDirectoryName(info.Exe)!,UseShellExecute=false };
        if (!info.SupportsInstances)
        {
            if (!string.IsNullOrEmpty(instance)) throw new InvalidOperationException("此启动器仅支持打开主界面，请在启动器中选择实例。");
            return psi;
        }
        psi.ArgumentList.Add("--dir");
        psi.ArgumentList.Add(info.DataRoot);
        if (instance!=null)
        {
            var root=Paths.Full(instance);
            if (!Format.Names.Equals(Path.GetDirectoryName(root),info.InstanceRoot))
                throw new InvalidDataException("目标不在当前启动器的实例库中，无法直接启动。");
            var install=Instances.Inspect(root,Side.Client);
            if (!Format.Names.Equals(install.Root,root) || !File.Exists(Path.Combine(root,"instance.cfg")) || !File.Exists(Path.Combine(root,"mmc-pack.json")))
                throw new InvalidDataException("启动目标缺少有效的 Prism 实例元数据。");
            if (install.Busy) throw new IOException("该客户端可能正在运行，请先检查启动器。");
            var id=Paths.Relative(Path.GetFileName(install.Root));
            if (id.StartsWith('-')) throw new InvalidDataException("实例目录名不能以减号开头。");
            psi.ArgumentList.Add("--launch");
            psi.ArgumentList.Add(id);
        }
        return psi;
    }
}
