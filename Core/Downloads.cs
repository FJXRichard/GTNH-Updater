using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace Gtnh;

public sealed record RemoteInfo(long Bytes, string? Tag, bool Ranges);
internal sealed record Partial(string Url, long Bytes, string? Tag, long[] Offsets);
internal sealed record Receipt(string Url, long Bytes, string Sha256, bool Temporary);
public sealed record CacheItem(string Name, long Bytes, bool Incomplete, bool Temporary,
    long Modified=0,string? Digest=null);

internal sealed record PackageLease(PackageFile File, FileStream Stream) : IDisposable
{
    public void Dispose()=>Stream.Dispose();
}

public sealed class Downloads(HttpClient http, string directory, UpdateControl? control=null)
{
    private sealed class RangeIgnoredException : Exception;
    public UpdateControl Control { get; }=control??new();
    public string DirectoryPath { get; } = Paths.Full(directory);
    const long Max = 4L * 1024 * 1024 * 1024;
    const int BufferSize = UpdateControl.BufferSize;
    internal const long CheckpointBytes=64L*1024*1024;
    static void Validate(Package p)
    {
        if (!CatalogService.Trusted(p)) throw new InvalidDataException("仅支持 GTNH 官方清单指定的整合包。");
    }
    string FileAt(Package p) { Validate(p); return Paths.Under(DirectoryPath, p.FileName); }

    public async Task<RemoteInfo> Probe(Package p, CancellationToken token)
    {
        Validate(p);
        try { return await Head(p, token); }
        catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
        {
            await Task.Delay(500,token);
            try { return await Head(p, token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new HttpRequestException("查询官方包大小超时。"); }
        }
    }

    private async Task<RemoteInfo> Head(Package p, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var request = new HttpRequestMessage(HttpMethod.Head, p.Url);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented or HttpStatusCode.Forbidden ||
            (response.IsSuccessStatusCode && response.Content.Headers.ContentLength is null or 0))
        {
            // Some mirrors implement GET only. Never buffer the body of a probe,
            // even if the server ignores the one-byte request.
            using var probe=new HttpRequestMessage(HttpMethod.Get,p.Url);
            probe.Headers.Range=new RangeHeaderValue(0,0);
            using var result=await http.SendAsync(probe,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
            result.EnsureSuccessStatusCode();
            if (result.StatusCode==HttpStatusCode.PartialContent)
            {
                var range=result.Content.Headers.ContentRange;
                if (range is not {From:0,To:0} || !range.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("服务器未正确返回安装包范围。");
                return Metadata(result,range.Length,true);
            }
            if (result.StatusCode!=HttpStatusCode.OK) throw new InvalidDataException("服务器未返回完整的安装包信息。");
            return Metadata(result,result.Content.Headers.ContentLength,false);
        }
        response.EnsureSuccessStatusCode();
        return Metadata(response,response.Content.Headers.ContentLength,
            response.Headers.AcceptRanges.Contains("bytes",StringComparer.OrdinalIgnoreCase));
    }

    private static RemoteInfo Metadata(HttpResponseMessage response,long? size,bool ranges)
    {
        if (size is null or <= 0 or > Max) throw new InvalidDataException("官网返回的 ZIP 文件大小无效。");
        var etag = response.Headers.ETag is { IsWeak: false } tag ? tag.ToString() : null;
        return new(size.Value, etag, etag != null && ranges);
    }

    private async Task<PackageLease> Inspect(Package p,string path,bool cached,bool fullCheck,
        Action<long,long> onCheck,CancellationToken token)
    {
        Control.Check(token);
        Paths.Regular(path);
        FileStream input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,
            BufferSize,FileOptions.Asynchronous);
        try
        {
            Control.Check(token);
            using var archive=PackArchive.Open(input,p,Control,token);
            var size=input.Length;
            var total=size+(fullCheck?archive.Bytes:0L);
            var hash=await PackArchive.Digest(input,token,Control,(done,_)=>onCheck(done,total));
            if(fullCheck)archive.Process(null,(done,_)=>onCheck(size+done,total),token,Control);
            return new(new(p,path,hash,size,cached),input);
        }
        catch { input.Dispose();throw; }
    }

    internal Receipt? Cached(Package package)
    {
        string path=FileAt(package);
        if (!File.Exists(path)) return null;
        Paths.Regular(path);
        if (File.Exists(path+".receipt")) Paths.Regular(path+".receipt");
        var stamp=AppStorage.Read<Receipt>(path+".receipt");
        if (stamp==null || stamp.Url!=package.Url || stamp.Bytes!=new FileInfo(path).Length ||
            stamp.Sha256 is not {Length:64})
            throw new InvalidDataException($"缓存里存在同名文件，但下载记录缺失或不匹配。请移出该文件，或核实来源后手动选择本地 ZIP：{path}");
        return stamp;
    }

    public async Task<PackageFile> Fetch(Package p,string? local,bool keep,Action<ProgressInfo> update,CancellationToken token)
    {
        using var lease=await Acquire(p,local,keep,update,token);
        return lease.File;
    }

    // Keep the exact same read-only handle from SHA-256 through extraction.
    // Never reopen by name between verification and use.
    internal async Task<PackageLease> Acquire(Package p,string? local,bool keep,Action<ProgressInfo> update,CancellationToken token)
    {
        var progress=new ProgressMeter(p.Side,update);
        void Check(long done,long total)=>progress.Emit("verify","核对整合包",done,total);
        if(!string.IsNullOrWhiteSpace(local))
        {
            var source=Paths.Full(local);
            Paths.CheckParents(Path.GetDirectoryName(source)!);
            return await Inspect(p,source,true,keep,Check,token);
        }

        string path=FileAt(p);
        Paths.OutsideGame(DirectoryPath);
        Directory.CreateDirectory(DirectoryPath);
        if(Cached(p) is { } stamp)
        {
            var opened=await Inspect(p,path,true,keep,Check,token);
            try
            {
                if(!Format.Names.Equals(stamp.Sha256,opened.File.Sha256)||stamp.Bytes!=opened.File.Bytes)
                    throw new InvalidDataException($"下载文件已更改，请移出后重新下载：{path}");
                if(keep&&stamp.Temporary)AppStorage.WriteJson(path+".receipt",stamp with{Temporary=false});
                return opened;
            }
            catch {opened.Dispose();throw;}
        }

        progress.Emit("download","连接 GTNH 官网",0,0);
        var remote=await Probe(p,token);
        string part=path+".part",journal=part+".json";
        if(File.Exists(journal))Paths.Regular(journal);
        if(File.Exists(path+".receipt"))
        {
            Paths.Regular(path+".receipt");
            if(AppStorage.Read<Receipt>(path+".receipt")?.Url!=p.Url)
                throw new IOException("无法核实同名下载记录，请检查缓存目录。");
        }
        var previous=AppStorage.Read<Partial>(journal);
        if(File.Exists(journal)&&previous?.Url!=p.Url)
            throw new IOException($"无法核实同名续传记录，请检查缓存目录：{journal}");
        long offset=0;
        if(File.Exists(part))
        {
            Paths.Regular(part);
            if(previous==null||previous.Url!=p.Url)
                throw new IOException($"同名文件不是可识别的临时下载，请移出后再试：{part}");
            // Older multi-range journals cannot be resumed as one continuous file.
            long length=new FileInfo(part).Length;
            if(remote.Ranges && previous.Bytes==remote.Bytes && previous.Tag==remote.Tag
                && previous.Offsets is [long n] && n>0 && n<=length && length<=remote.Bytes)
                offset=n;
        }
        var watch=Stopwatch.StartNew();
        long initial=offset,saved=-1;
        // One checkpoint per 64 MiB. A normal cancellation still records the
        // exact offset.
        void Journal()
        {
            if(saved==offset)return;
            AppStorage.WriteJson(journal,new Partial(p.Url,remote.Bytes,remote.Tag,[offset]));
            saved=offset;
        }
        for(int attempt=0;offset<remote.Bytes;attempt++)
        {
            Control.Check(token);
            Paths.OutsideGame(DirectoryPath);
            if(!remote.Ranges)offset=0;
            if(offset==0 && File.Exists(part))
            {
                if(AppStorage.Read<Partial>(journal)?.Url!=p.Url)throw new IOException("同名临时文件已变化。");
                Paths.Regular(part);
                File.Delete(part);
                initial=0;saved=-1;
            }
            EnsureSpace(DirectoryPath,remote.Bytes-offset);
            try
            {
                using var file=new FileStream(part,offset==0?FileMode.CreateNew:FileMode.Open,offset==0?FileAccess.Write:FileAccess.ReadWrite,
                    FileShare.Read,BufferSize,FileOptions.SequentialScan);
                Control.Check(token);
                if(offset>file.Length)throw new InvalidDataException("续传文件大小已变化。");
                if(offset>0)Paths.SingleLink(file);
                file.Position=offset;
                Journal();
                Control.Check(token);
                try
                {
                    await Transfer(file,p,remote,offset,n=>{
                        offset+=n;
                        if(offset-saved>=CheckpointBytes)Journal();
                        progress.Emit("download",p.FileName,offset,remote.Bytes,
                            (offset-initial)/Math.Max(.1,watch.Elapsed.TotalSeconds));
                    },token);
                    file.Flush();
                    if(file.Length!=remote.Bytes)throw new InvalidDataException("下载长度校验失败。");
                }
                finally{Journal();}
            }
            catch(RangeIgnoredException) when(remote.Ranges)
            {
                // A server can advertise ranges but ignore them. Only one worker exists.
                remote=remote with{Ranges=false};
                offset=0;
            }
            catch(Exception e) when(!token.IsCancellationRequested && attempt<2
                && e is HttpRequestException or HttpIOException or EndOfStreamException or OperationCanceledException)
            {
                await Task.Delay(1200*(attempt+1),token);
            }
            catch(OperationCanceledException e) when(!token.IsCancellationRequested)
            { throw new HttpRequestException("下载连接超时，可稍后重试续传。",e); }
        }
        Control.Check(token);
        PackageLease lease;
        try {lease=await Inspect(p,part,false,keep,Check,token);}
        catch(InvalidDataException)
        {
            File.Delete(part);
            File.Delete(journal);
            throw;
        }
        try
        {
            // Finish the receipt once the verified package has been renamed.
            token.ThrowIfCancellationRequested();
            File.Move(part,path);
            AppStorage.WriteJson(path+".receipt",new Receipt(p.Url,lease.File.Bytes,lease.File.Sha256,!keep));
            File.Delete(journal);
            return lease with {File=lease.File with{Path=path}};
        }
        catch{lease.Dispose();throw;}
    }

    internal async Task Transfer(Stream output,Package p,RemoteInfo remote,long start,Action<int> advance,CancellationToken token)
    {
        Validate(p);
        Control.Check(token);
        using var request=new HttpRequestMessage(HttpMethod.Get,p.Url);
        if(remote.Ranges)
        {
            request.Headers.Range=new RangeHeaderValue(start,remote.Bytes-1);
            request.Headers.IfRange=new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(remote.Tag!));
        }
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        response.EnsureSuccessStatusCode();
        var range=response.Content.Headers.ContentRange;
        if(remote.Ranges&&response.StatusCode==HttpStatusCode.OK && range==null)throw new RangeIgnoredException();
        if(remote.Ranges&&(response.StatusCode!=HttpStatusCode.PartialContent||range?.From!=start
            ||!range.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase)
            ||range.To!=remote.Bytes-1||range.Length!=remote.Bytes
            ||(response.Headers.ETag!=null&&response.Headers.ETag.ToString()!=remote.Tag)))
            throw new InvalidDataException("下载源返回的文件范围与请求不一致。");
        if(!remote.Ranges&&(response.StatusCode!=HttpStatusCode.OK || range!=null) ||
            response.Content.Headers.ContentLength is long len && len!=remote.Bytes-start)
            throw new InvalidDataException("服务器返回的安装包长度不匹配。");
        await using var input=await response.Content.ReadAsStreamAsync(timeout.Token);
        var buffer=ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            for(long pos=start;pos<remote.Bytes;)
            {
                Control.Check(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                int n=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(remote.Bytes-pos,BufferSize)),timeout.Token);
                timeout.CancelAfter(Timeout.Infinite);
                if(n==0)throw new EndOfStreamException("连接提前中断。");
                Control.Check(token);
                output.Write(buffer,0,n);
                pos+=n;
                advance(n);
            }
        }
        finally{ArrayPool<byte>.Shared.Return(buffer);}
    }

    public static void EnsureSpace(string path, long needed)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Paths.Full(path))!);
        if (drive.AvailableFreeSpace < needed)
            throw new IOException($"{drive.Name} 空间不足，需要 {Format.Bytes(needed)}，可用 {Format.Bytes(drive.AvailableFreeSpace)}。");
    }

    internal bool RemoveTemporary(PackageLease lease)
    {
        var file=lease.File;
        string path = FileAt(file.Package);
        if (!Format.Names.Equals(file.Path, path)) return false;
        Paths.OutsideGame(DirectoryPath);
        if (!File.Exists(path) || !File.Exists(path+".receipt")) return false;
        Paths.Regular(path+".receipt");
        var stamp = AppStorage.Read<Receipt>(path + ".receipt");
        if (stamp is not {Temporary:true} || stamp.Url != file.Package.Url || stamp.Bytes!=file.Bytes ||
            !Format.Names.Equals(stamp.Sha256,file.Sha256)) return false;
        Paths.Regular(path);
        using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(!Paths.SameFile(lease.Stream,read))throw new IOException("缓存内的 ZIP 已经被替换，已保留该文件。");
        File.Delete(path);
        File.Delete(path + ".receipt");
        return true;
    }

    public CacheItem[] List(Catalog catalog)
    {
        if (!Directory.Exists(DirectoryPath)) return [];
        Paths.OutsideGame(DirectoryPath);
        var items = new List<CacheItem>();
        var known=catalog.Releases.SelectMany(r=>r.Packages).DistinctBy(p=>p.FileName,Format.Names)
            .ToDictionary(p=>p.FileName,Format.Names);
        // Enumerate actual receipts, instead of probing hundreds of nonexistent files.
        foreach(var receipt in Directory.EnumerateFiles(DirectoryPath,"GT_New_Horizons_*"))
        {
            var name=Path.GetFileName(receipt);
            bool part=name.EndsWith(".part.json",StringComparison.OrdinalIgnoreCase);
            if(!part&&!name.EndsWith(".receipt",StringComparison.OrdinalIgnoreCase))continue;
            if(!known.TryGetValue(part?name[..^10]:name[..^8],out var p))continue;
            Paths.Regular(receipt);
            var path = FileAt(p);
            if (!part && File.Exists(path) && AppStorage.Read<Receipt>(receipt) is { } stamp && stamp.Url == p.Url
                && new FileInfo(path).Length==stamp.Bytes)
                items.Add(new(p.FileName,stamp.Bytes,false,stamp.Temporary,File.GetLastWriteTimeUtc(path).Ticks,stamp.Sha256));
            if (part && File.Exists(path + ".part") && AppStorage.Read<Partial>(receipt)?.Url == p.Url)
                items.Add(new(p.FileName + ".part", new FileInfo(path + ".part").Length, true, true,
                    File.GetLastWriteTimeUtc(path+".part").Ticks));
        }
        return items.ToArray();
    }

    public async Task<int> ClearTemporary(Catalog catalog,CacheItem[] confirmed,CancellationToken token=default)
    {
        int deleted=0;
        foreach (var entry in List(catalog).Where(x => x.Temporary && confirmed.Contains(x)))
        {
            var path = Paths.Under(DirectoryPath, entry.Name);
            Paths.Regular(path);
            Control.Check(token);
            using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,
                BufferSize,FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(read.Length!=entry.Bytes || File.GetLastWriteTimeUtc(path).Ticks!=entry.Modified)continue;
            if(!entry.Incomplete && !Format.Names.Equals(entry.Digest,
                await PackArchive.Digest(read,token,Control,(_,_)=>{})))continue;
            Control.Check(token);
            using var current=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(!Paths.SameFile(read,current))continue;
            File.Delete(path);
            File.Delete(path + (entry.Incomplete ? ".json" : ".receipt"));
            deleted++;
        }
        return deleted;
    }
}

internal sealed class ProgressMeter(Side? kind, Action<ProgressInfo> publish)
{
    private long last = -1000;
    private string? phase;
    public void Emit(string step, string text, long position, long max, double rate = 0)
    {
        long now = Environment.TickCount64;
        if (phase == step && position < max && now - last < 110) return;
        phase = step;
        last = now;
        publish(new(step, text, kind, position, max, rate));
    }
}
