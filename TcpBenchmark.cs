using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Renci.SshNet;

namespace FrameControlCenter;

internal sealed partial class Session
{
    internal SshCommand TcpTestCommand(int seconds,int streams,bool upload) =>
        ssh.CreateCommand(Python("tcp_benchmark.py",JsonSerializer.Serialize(new{seconds,streams,upload})));
}

internal static partial class TransferBenchmark
{
    sealed record TcpReading(long Bytes,double Seconds,Pings Ping);

    static async Task<Sample> MeasureTcp(Session session,Route route,int round,int seconds,int streams,
        Pings idle,Action<Update> report,CancellationToken token)
    {
        var up=await TcpDirection(session,route,round,seconds,streams,true,report,token);
        var down=await TcpDirection(session,route,round,seconds,streams,false,report,token);
        return new(route.Mode,round,up.Bytes,down.Bytes,up.Seconds,down.Seconds,idle,up.Ping,down.Ping);
    }

    static async Task<TcpReading> TcpDirection(Session session,Route route,int round,int seconds,int streams,
        bool upload,Action<Update> report,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var phase=upload?"upload":"download";
        report(new(route.Mode,round,phase));
        var peer=IPAddress.Parse(route.Peer!);
        var local=IPAddress.Parse(route.Local!);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds+20));
        var ct=limit.Token;
        using var command=session.TcpTestCommand(seconds,streams,upload);
        var remote=command.ExecuteAsync(ct);
        using var output=new StreamReader(command.OutputStream);
        var clients=new List<TcpClient>();
        try
        {
            // Only the pinned SSH session supplies the ephemeral port and tickets.
            // The PC binds to the same interface as that session, even on Wi-Fi.
            using var hello=JsonDocument.Parse(await output.ReadLineAsync(ct)??throw new EndOfStreamException());
            int port=hello.RootElement.GetProperty("port").GetInt32();
            var tickets=hello.RootElement.GetProperty("tickets");
            if(port is <1024 or >65535 || tickets.GetArrayLength()!=streams)throw new InvalidDataException();
            for(int i=0;i<streams;i++)
            {
                var client=new TcpClient(new IPEndPoint(local,0)){NoDelay=true};
                clients.Add(client);
                using var connect=CancellationTokenSource.CreateLinkedTokenSource(ct);
                connect.CancelAfter(TimeSpan.FromSeconds(5));
                await client.ConnectAsync(peer,port,connect.Token);
                var socket=client.GetStream();
                var ticket=Convert.FromHexString(tickets[i].GetString()!);
                if(ticket.Length!=32)throw new InvalidDataException();
                await socket.WriteAsync(ticket,connect.Token);
                var ack=new byte[1];
                await socket.ReadExactlyAsync(ack,connect.Token);
                if(ack[0]!='R')throw new InvalidDataException();
            }

            var result=await Pump(clients,peer,seconds,upload,
                (done,elapsed)=>report(new(route.Mode,round,phase,done,elapsed)),ct);
            // Validate receiver byte totals over SSH, outside the measured interval.
            var counts=JsonSerializer.Deserialize<long[]>(await output.ReadLineAsync(ct)??throw new EndOfStreamException());
            await remote;
            if(command.ExitStatus!=0 || counts==null || !result.Counts.SequenceEqual(counts) || counts.Any(n=>n<=0))
                throw new IOException(L10n.T("speed.byteMismatch"));
            return new(counts.Sum(),result.Seconds,result.Ping);
        }
        catch(Exception) when(token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch(Exception e) when(e is SocketException or EndOfStreamException or OperationCanceledException
            or JsonException or InvalidDataException)
        {
            throw new IOException(L10n.T("speed.tcpError"),e);
        }
        finally
        {
            foreach(var client in clients)client.Dispose();
            limit.Cancel();
            try { await remote; } catch(Exception) when(remote.IsCanceled || remote.IsFaulted) { }
        }
    }

    // Measure through the last received byte/FIN. Parallel streams share one
    // clock and a single ping sampler, independent of the stream count.
    static async Task<(long[] Counts,double Seconds,Pings Ping)> Pump(List<TcpClient> clients,
        IPAddress peer,int seconds,bool upload,Action<long,double> progress,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock=new Stopwatch();
        long total=0;
        async Task<long> Run(TcpClient client)
        {
            var socket=client.GetStream();
            var buffer=RandomNumberGenerator.GetBytes(128*1024);
            long bytes=0;
            await gate.Task;
            try
            {
                await socket.WriteAsync(new byte[]{(byte)'G'},stop.Token);
                if(upload)
                {
                    while(clock.Elapsed.TotalSeconds<seconds)
                    {
                        await socket.WriteAsync(buffer,stop.Token);
                        bytes+=buffer.Length;
                        Interlocked.Add(ref total,buffer.Length);
                    }
                    client.Client.Shutdown(SocketShutdown.Send);
                    if(await socket.ReadAsync(buffer,stop.Token)!=0)throw new InvalidDataException();
                }
                else
                {
                    int n;
                    while((n=await socket.ReadAsync(buffer,stop.Token))>0)
                    {
                        bytes+=n;
                        Interlocked.Add(ref total,n);
                    }
                }
                return bytes;
            }
            catch { stop.Cancel(); throw; }
        }
        var workers=Task.WhenAll(clients.Select(Run));
        var sampler=Probe(peer,false,stop.Token);
        clock.Start();
        gate.SetResult();
        try
        {
            while(await Task.WhenAny(workers,Task.Delay(150,token))!=workers)
            {
                token.ThrowIfCancellationRequested();
                progress(Interlocked.Read(ref total),clock.Elapsed.TotalSeconds);
            }
            var counts=await workers;
            clock.Stop();
            stop.Cancel();
            return (counts,clock.Elapsed.TotalSeconds,await sampler);
        }
        finally
        {
            stop.Cancel();
            await sampler;
            try { await workers; } catch(Exception) when(workers.IsCanceled || workers.IsFaulted) { }
        }
    }
}
