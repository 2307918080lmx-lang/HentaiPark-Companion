namespace Park.Library;

public sealed record LocalBackup(string Name,long Size,long WrittenUtc);

/// <summary>Operations are restricted to a direct, regular .parkbak snapshot of the managed directory.</summary>
public static class LocalBackups
{
    private static bool Plain(FileSystemInfo entry)=> (entry.Attributes&FileAttributes.ReparsePoint)==0;
    public static LocalBackup[] List(string directory){
        var dir=new DirectoryInfo(Path.GetFullPath(directory));
        if(!dir.Exists)return [];
        if(!Plain(dir))throw new IOException();
        return dir.EnumerateFiles("*.parkbak",SearchOption.TopDirectoryOnly).Where(Plain)
            .Select(f=>new LocalBackup(f.Name,f.Length,f.LastWriteTimeUtc.Ticks))
            .OrderByDescending(f=>f.WrittenUtc).ThenByDescending(f=>f.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static string PathFor(string directory,LocalBackup snapshot){
        if(string.IsNullOrWhiteSpace(snapshot.Name)||Path.GetFileName(snapshot.Name)!=snapshot.Name||
            !string.Equals(Path.GetExtension(snapshot.Name),".parkbak",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        var dir=new DirectoryInfo(Path.GetFullPath(directory));
        var f=new FileInfo(Path.Combine(dir.FullName,snapshot.Name));
        if(!dir.Exists||!Plain(dir)||!f.Exists||!Plain(f)||f.Length!=snapshot.Size||f.LastWriteTimeUtc.Ticks!=snapshot.WrittenUtc)throw new IOException();
        return f.FullName;
    }
    public static void Delete(string directory,LocalBackup snapshot)=>File.Delete(PathFor(directory,snapshot));
}