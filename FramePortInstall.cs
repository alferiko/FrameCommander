using System.Security.Cryptography;

namespace FrameControlCenter;

internal sealed partial class FramePort
{
    // Match the exact agent inside the pinned, verified Windows distribution. Never take code from game YAML.
    internal const string AgentHash="9B2891E82B6D1B27A7423340141B4C6E15750D00DD3B2C28A64FB0BAEC9712C7";

    internal static void CheckInstall(Session session,string id,string build,string folder,string package,string launchId,bool update,long size=0)
    {
        var check=session.Utility(new{op="check",id,build,folder,package,launchId,update,size},"fp_install.py");
        if(!check.GetProperty("ok").GetBoolean())throw new IOException(L10n.T("native.couldNotVerifyFrameportInstallation"));
    }

    internal static string Deploy(Session session,Prepared prepared,string dir,string stage,string id,string build,
        string title,string folder,string launchId,bool update,Action<object> progress,CancellationToken cancel)
    {
        string Digest(string path){
            cancel.ThrowIfCancellationRequested();
            using var input=File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }
        var apk=Path.Combine(dir,"base.apk");
        var sha256=prepared.Sha;
        var configureOnly=prepared.ConfigureOnly;
        var files=Directory.GetFiles(stage).ToDictionary(f=>Path.GetFileName(f),Digest);
        if(files.GetValueOrDefault("agent.py")!=AgentHash||files.GetValueOrDefault("configuration.json")!=prepared.Configuration)
            throw new IOException(L10n.T("native.frameportLauncherOrSettingsFailedVerification"));
        var root=Filesystem.Child(session.Home,"devkit-game",false);
        var target=Filesystem.Child(root,folder,false);
        var stageName=Path.GetFileName(stage);
        var copy=new Transfer(session.Files,true,progress,cancel);
        if(update&&!configureOnly)File.Move(apk,Path.Combine(stage,"game.apk"));
        copy.Add(update?stage:dir);
        if(!update){
            var directory=session.Devkit(new{op="check",name=folder,entry="launch.sh",runtime="frameport",size=copy.Size})
                .GetProperty("root").GetString();
            if(root!=directory)throw new IOException(L10n.T("native.sshAndSftpHomeFoldersDiffer"));
        }
        CheckInstall(session,id,build,folder,prepared.Package,launchId,update,copy.Size);
        cancel.ThrowIfCancellationRequested();
        copy.Copy(update?target:root,update?stageName:folder,false,false);
        progress(new{current=L10n.T("native.frameportConfiguringLeptonAndRegisteringWith"),done=copy.Size,total=copy.Size,registering=true});
        var response=session.Utility(new{
            op="apply",id,build,title,folder,launchId,update,configureOnly,stage=stageName,sha256,files,version=Version,
            package=prepared.Package,revision=prepared.Revision,profile=prepared.Profile,alternate=prepared.Alternate,patched=prepared.Patched
        },"fp_install.py",timeout:1200);
        if(!response.GetProperty("ok").GetBoolean()||response.GetProperty("configuration").GetString()!=prepared.Configuration)
            throw new IOException(L10n.T("native.headsetDidNotConfirmFrameportSettings"));
        return target;
    }
}
