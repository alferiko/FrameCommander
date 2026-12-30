using System.Text.Json;

namespace FrameControlCenter;

internal sealed partial class MainForm
{
    Session? catalogPeer;
    string catalogSync = "idle";
    int syncGeneration;

    async Task<CommunityCatalog.FeedInfo> ModuleFeed(string operation, JsonElement args)
    {
        long Number(string name) => args.TryGetProperty(name,out var field) && field.ValueKind==JsonValueKind.Number &&
            field.TryGetInt64(out long value) ? value : -1;
        var result=await Task.Run(async ()=>operation switch {
            "moduleFeedCheck" => await community.CheckFeed(),
            "moduleFeedRollback" => await community.RollbackFeed(Number("revision"),Number("previousRevision")),
            "moduleFeedResume" => await community.ResumeFeed(Number("revision")),
            _ => community.FeedStatus()
        });
        if(session is not {Connected:true} device || catalogPeer!=device)return result with {Sync="idle"};
        if(operation!="moduleFeedStatus" && catalogSync!="incompatible" && (result.Status is "updated" or "rollback" || catalogSync=="failed"))
            QueueCatalog(device);
        return result with {Sync=catalogSync};
    }

    // Only the normal, host-key-verified companion handshake can opt a session into sync.
    void OnCompanionState(Session device, JsonElement state, bool enabled)
    {
        if(!enabled || !state.TryGetProperty("managed",out var managed) || !managed.GetBoolean()){
            syncGeneration++;
            catalogPeer=enabled?device:null;
            catalogSync=enabled?"incompatible":"idle";
            return;
        }
        catalogPeer=device;
        QueueCatalog(device,state);
    }

    void QueueCatalog(Session device,JsonElement? state=null)
    {
        int generation=++syncGeneration;
        catalogSync="pending";
        _=SyncCatalog(device,generation,state);
    }

    async Task SyncCatalog(Session device,int generation,JsonElement? initial)
    {
        bool Current()=>generation==syncGeneration && !shuttingDown && session==device && device.Connected;
        try{
            var token=device.Lifetime;
            // Do not block connection, the VR panel or an ongoing file operation.
            await Task.Yield();
            while(Current()){
                await remoteGate.WaitAsync(token);
                try{
                    if(!Current())return;
                    if(!LinkBusy && job==null && pendingCopy==null && !editingFiles && !backingUp && !repairingGame && !removingGame){
                        var result=await Task.Run(()=>{
                            var state=initial??CompanionInstaller.Request(device,"companionStatus");
                            var target=community.ForHeadset();
                            string decision=ModuleSync.Decide(target,state);
                            return decision=="send" ? ModuleSync.Send(device,target,state) : decision;
                        },token);
                        if(!Current())return;
                        if(result!="pending"){catalogSync=result;return;}
                    }
                }finally{remoteGate.Release();}
                initial=null;
                await Task.Delay(TimeSpan.FromSeconds(15),token);
            }
        }catch(Exception){
            // A failed catalog transfer must never abort the SSH session or companion autostart.
            if(generation==syncGeneration)catalogSync="failed";
        }
    }
}

internal static class ModuleSync
{
    internal static string Decide(CommunityCatalog.HeadsetFeed target, JsonElement state)
    {
        if(!state.GetProperty("installed").GetBoolean())return "idle";
        if(!state.TryGetProperty("managed",out var managed) || !managed.GetBoolean() ||
            !state.TryGetProperty("catalogEngine",out var engine) || engine.GetInt32()!=CommunityCatalog.CatalogEngine)
            return "incompatible";
        long baseline=state.GetProperty("catalogBase").GetInt64();
        long revision=state.GetProperty("catalogRevision").GetInt64();
        string? digest=state.GetProperty("catalogDigest").GetString();
        if(revision==target.Revision)return baseline==revision || target.Digest==digest?"done":"failed";
        // Never undo a different PC's newer catalog when connecting from an old or offline PC.
        if(target.Revision<baseline || revision>target.Revision &&
            (target.RollbackFrom!=revision || target.RollbackDigest!=digest))return "newer";
        if(target.Revision>baseline && target.Bytes==null)return "incompatible";
        return state.TryGetProperty("deferred",out var busy) && busy.GetBoolean()?"pending":"send";
    }

    internal static string Send(Session device, CommunityCatalog.HeadsetFeed target, JsonElement state)
    {
        var baseline=state.GetProperty("catalogBase").GetInt64();
        long previousRevision=state.GetProperty("catalogRevision").GetInt64();
        string? previousDigest=state.GetProperty("catalogDigest").GetString();
        string? previous=state.GetProperty("version").GetString();
        bool rollback=target.Revision<previousRevision;
        bool bundled=target.Revision==baseline;
        string token=bundled?"":Guid.NewGuid().ToString("N");
        string sha256=bundled?"":target.Digest;
        string path=device.Home.TrimEnd('/')+"/.fc-catalog-"+token+".json";
        bool created=false;
        try{
            if(!bundled){
                using var output=device.Files.Open(path,FileMode.CreateNew,FileAccess.Write);
                created=true;
                output.Write(target.Bytes!);
            }
            var result=device.Utility(new {action="catalog",token,sha256,previous,previousRevision,
                previousDigest,expectedRevision=target.Revision,rollback},"companion.py",30);
            return result.GetProperty("catalogRevision").GetInt64()==target.Revision &&
                result.GetProperty("catalogDigest").GetString()==sha256?"done":"failed";
        }catch(IOException ex) when(ex.Message is "companion.busy" or "companion.conflict"){
            return "pending";
        }finally{
            if(created && device.Files.IsConnected)
                try{device.Files.DeleteFile(path);}catch{/* Link may already be down. */}
        }
    }
}
