// Standalone timings for two otherwise unpriced parts of M1. No server, network or signer.
using System.Diagnostics;
using System.Security.Cryptography;
using static System.Buffers.Binary.BinaryPrimitives;

string dir=Directory.CreateDirectory(Path.Combine("obj",Guid.NewGuid().ToString("N"))).FullName;
var timings=new Dictionary<string,List<double>>();
void Time(string label, int iteration, Action action, int n=1) {
    long start=Stopwatch.GetTimestamp();
    action();
    double us=Stopwatch.GetElapsedTime(start).TotalMicroseconds/n;
    if(iteration<0) return;
    if(!timings.TryGetValue(label,out var sample)) timings[label]=sample=[];
    sample.Add(us);
}
void Install(byte[] product,byte[] hash,string tmp) {
    using (var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write)) {
        stream.Write(product);
        if(!SHA256.HashData(product).SequenceEqual(hash)) throw new Exception("hash");
        stream.Flush(true);
    }
    File.Move(tmp, Path.Combine(Path.GetDirectoryName(tmp)!,Convert.ToHexString(hash)));
}

byte[] a=new byte[32], b=new byte[40];
WriteInt64LittleEndian(a,1234);
WriteInt64LittleEndian(a.AsSpan(16),-77);
byte[] layout=SHA256.HashData("vel,pos,spin"u8);
byte[] root=new byte[72], digest=new byte[32];
layout.CopyTo(root,0);
const int N=10000;
for (int edit=-3;edit<10;edit++) {
    byte[] image=new byte[65536], plan=new byte[1204];
    WriteInt32LittleEndian(image,edit);
    byte[] ih=[],ph=[];
    Time("hash image, embed digest and hash plan",edit,()=>{
        ih=SHA256.HashData(image);
        ih.CopyTo(plan,0);
        ph=SHA256.HashData(plan);
    });
    // Separate stores on one disk, sequentially. Read after rename for host.map.
    for(int node=0;node<4;node++) {
        var folder=Directory.CreateDirectory(Path.Combine(dir,node.ToString())).FullName;
        Time($"node {node} stage two products",edit,()=>{
            Install(image,ih,Path.Combine(folder,"i.tmp"));
            Install(plan,ph,Path.Combine(folder,"p.tmp"));
        });
        Time("read and rehash local image",edit,()=>{
            var bytes=File.ReadAllBytes(Path.Combine(folder,Convert.ToHexString(ih)));
            if(!SHA256.HashData(bytes).SequenceEqual(ih)) throw new Exception("read");
        });
    }
    Time("reorder, default, hash block and root",edit,()=>{
        for(int i=0;i<N;i++) {
            a.AsSpan(16,16).CopyTo(b);
            a.AsSpan(0,16).CopyTo(b.AsSpan(16));
            b.AsSpan(32).Clear();
            WriteInt64LittleEndian(root.AsSpan(32),i);
            SHA256.HashData(b,root.AsSpan(40));
            SHA256.HashData(root,digest);
        }
    },N);
    if(ReadInt64LittleEndian(b)!=-77 || ReadInt64LittleEndian(b.AsSpan(16))!=1234 ||
       ReadInt64LittleEndian(b.AsSpan(32))!=0) throw new Exception("fields");
}
foreach(var (label,t) in timings) {
    t.Sort();
    Console.WriteLine($"{label}: {t.Count} samples, us min {t[0]:F3}, median {(t[t.Count/2-1]+t[t.Count/2])/2:F3}, max {t[^1]:F3}");
}
