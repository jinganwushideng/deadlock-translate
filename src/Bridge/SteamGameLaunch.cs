using System.Diagnostics;

namespace DeadlockTranslate;

// Steam expands %command% after --steam-game. Never interpret the game's arguments
// as backend options or put them through cmd.exe / another shell.
public sealed record SteamGameLaunch(string Executable,string[] Arguments,string WorkingDirectory) {
    public static (string[] Backend,SteamGameLaunch? Game) Split(string[] arguments){
        var marker=Array.IndexOf(arguments,"--steam-game");
        if(marker<0)return (arguments,null);
        if(marker+1>=arguments.Length)throw new ArgumentException("Steam 未提供游戏命令；启动选项必须包含 %command%");
        var executable=arguments[marker+1];
        if(!Path.IsPathFullyQualified(executable) || !executable.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
            throw new ArgumentException("Steam 游戏程序路径无效");
        return (arguments[..marker],new(Path.GetFullPath(executable),arguments[(marker+2)..],Environment.CurrentDirectory));
    }
    public void Validate(string expectedExecutable){
        if(!string.Equals(Executable,Path.GetFullPath(expectedExecutable),StringComparison.OrdinalIgnoreCase))
            throw new StartupFault("steam-game-mismatch","Steam 的游戏路径与同频安装记录不一致。请在安装器里确认 Deadlock 目录并重新配置启动项。");
        if(string.Equals(Executable,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("拒绝递归启动翻译程序");
        if(Arguments==null||Arguments.Length>128||Arguments.Any(a=>a==null||a.Length>16384)||Arguments.Sum(a=>a.Length)>32768)
            throw new ArgumentException("游戏参数长度无效");
        if(!Path.IsPathFullyQualified(WorkingDirectory)||!Directory.Exists(WorkingDirectory))throw new ArgumentException("游戏工作目录无效");
    }
    public Process Start(string expectedExecutable){
        Validate(expectedExecutable);
        var info=new ProcessStartInfo(Executable){UseShellExecute=false,WorkingDirectory=WorkingDirectory};
        foreach(var argument in Arguments)info.ArgumentList.Add(argument);
        // Keep Steam's original environment. Only fill absent known Deadlock IDs.
        if(!info.Environment.TryGetValue("SteamAppId",out var appId)||string.IsNullOrEmpty(appId))info.Environment["SteamAppId"]="1422450";
        if(!info.Environment.TryGetValue("SteamGameId",out var gameId)||string.IsNullOrEmpty(gameId))info.Environment["SteamGameId"]="1422450";
        var process=Process.Start(info)??throw new InvalidOperationException("游戏启动失败");
        // The translation backend runs below normal priority. Do not transfer that to a PvP game.
        try{process.PriorityClass=ProcessPriorityClass.Normal;}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        return process;
    }
}
