// DryDock - Copyright (c) 2027 uboatsalamander
// SPDX-License-Identifier: CC-BY-NC-SA-4.0
// https://creativecommons.org/licenses/by-nc-sa/4.0/
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
namespace DryDock;
internal sealed class FingerprintCache : IDisposable
{
    private readonly SqliteConnection db;
    private readonly SqliteTransaction tx;
    private readonly SqliteCommand read,write;
    private readonly bool full;
    private bool committed;
    internal FingerprintCache(string root,bool full)
    {
        this.full=full;
        db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"database.sqlite"),DefaultTimeout=10,Pooling=false}.ToString());
        db.Open();
        tx=db.BeginTransaction();
        read=db.CreateCommand();read.Transaction=tx;read.CommandText="SELECT hash FROM file_fingerprint WHERE path=$path AND size=$size AND stamp=$stamp AND created=$created";
        write=db.CreateCommand();write.Transaction=tx;write.CommandText="INSERT INTO file_fingerprint(path,size,stamp,created,hash) VALUES($path,$size,$stamp,$created,$hash) ON CONFLICT(path) DO UPDATE SET size=excluded.size,stamp=excluded.stamp,created=excluded.created,hash=excluded.hash";
        foreach(var cmd in new[]{read,write}){cmd.Parameters.Add("$path",SqliteType.Text);cmd.Parameters.Add("$size",SqliteType.Integer);cmd.Parameters.Add("$stamp",SqliteType.Integer);cmd.Parameters.Add("$created",SqliteType.Integer);}
        write.Parameters.Add("$hash",SqliteType.Blob);
    }
    private static (long Size,long Stamp,long Created) Stat(string path)
    {
        var f=new FileInfo(path);
        if(!f.Exists||(f.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Missing or linked file: "+path);
        return (f.Length,f.LastWriteTimeUtc.Ticks,f.CreationTimeUtc.Ticks);
    }
    internal byte[] Hash(string path,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();path=Path.GetFullPath(path);var before=Stat(path);
        void Bind(SqliteCommand cmd){cmd.Parameters["$path"].Value=path;cmd.Parameters["$size"].Value=before.Size;cmd.Parameters["$stamp"].Value=before.Stamp;cmd.Parameters["$created"].Value=before.Created;}
        if(!full){Bind(read);if(read.ExecuteScalar() is byte[] saved&&saved.Length==32&&Stat(path)==before)return saved;}
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using(var stream=File.OpenRead(path)){var buffer=new byte[65536];int n;while((n=stream.Read(buffer))>0){ct.ThrowIfCancellationRequested();hash.AppendData(buffer,0,n);}}
        if(Stat(path)!=before)throw new IOException("File changed during validation: "+path);
        var result=hash.GetHashAndReset();Bind(write);write.Parameters["$hash"].Value=result;write.ExecuteNonQuery();return result;
    }
    internal void Complete(){tx.Commit();committed=true;}
    public void Dispose(){read.Dispose();write.Dispose();if(!committed)try{tx.Rollback();}catch(SqliteException){}tx.Dispose();db.Dispose();}
}
