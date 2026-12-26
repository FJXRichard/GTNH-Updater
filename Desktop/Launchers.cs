using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Gtnh.Desktop;

internal static class Launchers
{
    private static IEnumerable<string> PrismPaths()
    {
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var user=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(local,@"Programs\PrismLauncher\prismlauncher.exe");
        yield return Path.Combine(pf,@"PrismLauncher\prismlauncher.exe");
        yield return Path.Combine(local,@"PrismLauncher\prismlauncher.exe");
        yield return Path.Combine(user,@"scoop\apps\prismlauncher\current\prismlauncher.exe");
        foreach(var key in new[]{@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismLauncher",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismLauncher"})
            if(Registry.GetValue(key,"InstallLocation","") is string dir && Path.IsPathFullyQualified(dir))
                yield return Path.Combine(dir,"prismlauncher.exe");
    }

    public static LauncherInfo? Find(UserSettings settings)
    {
        if(settings.LauncherOff)return null;
        bool auto=string.IsNullOrWhiteSpace(settings.LauncherExe);
        string? file=auto ? PrismPaths().FirstOrDefault(File.Exists) : settings.LauncherExe;
        if(file==null)return null;
        return Launcher.Resolve(file,Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),settings.LauncherData,auto);
    }

    public static Installation[] Scan(UserSettings settings,LauncherInfo? info,bool discover,CancellationToken token)
    {
        var roots=new List<(Side Side,string Root)>();
        if(discover)
        {
            if(Directory.Exists(settings.ClientLibrary))roots.Add((Side.Client,settings.ClientLibrary));
            if(Directory.Exists(settings.ServerLibrary))roots.Add((Side.Server,settings.ServerLibrary));
            if(info is {Connected:true,SupportsInstances:true})
            {
                roots.Add((Side.Client,info.InstanceRoot));
                if(Directory.GetParent(info.InstanceRoot) is { } parent)
                    roots.Add((Side.Server,Path.Combine(parent.FullName,"servers")));
            }
            roots.AddRange(Instances.CommonRoots());
        }
        return Instances.Discover(roots.DistinctBy(x=>(x.Side,x.Root.ToUpperInvariant())),settings.Saved,token);
    }
}
