using System.Text;
using System.Text.Json;
using Timer=System.Windows.Forms.Timer;

internal sealed partial class CommandBar
{
    private readonly Timer pulse=new(){Interval=1000};
    private readonly NativeVision vision=new();
    private readonly StringBuilder history=new();
    private readonly byte[] silence=new byte[32000];
    private NativeAudio? audio;
    private NativeSession? session;
    private bool ready,microphone,unreadReply;
    private int loudness=85;
    private const int CommandLimit=1000;
    private bool acknowledgeInterrupts;
    private int pendingStops,pendingBarges,highestRevision,cancelledThrough;
    private readonly Dictionary<string,int> taskRevisions=new();
    private string queued="",reply="",media="",proposal="";
    private int revision;

    private void Dispatch(NativeSession source,Action action)
    {
        if(quitting || IsDisposed || !IsHandleCreated)return;
        try{ BeginInvoke(()=>{if(session==source&&!quitting)action();}); }
        catch(InvalidOperationException) when(quitting || !IsHandleCreated){ }
    }

    private void ShowAnswer(string text)
    {
        if(approval)return;
        answer.Text=text;
        if(folded && !follow){unreadReply=true;dirty=true;return;}
        unreadReply=false;
        expanded=true;
        ResizeBar();
        answer.Select(answer.TextLength,0);
        answer.ScrollToCaret();
    }

    private void SendText()
    {
        string command=prompt.Text.Trim();
        if(command.Length==0)return;
        if(command.EnumerateRunes().Count()>CommandLimit){ShowAnswer($"每次最多输入 {CommandLimit} 个字符，草稿已保留。");return;}
        if(approval){Status("请先确认或取消");return;}
        if(queued.Length>0 && !ready){ShowAnswer("正在连接，已保留草稿。");return;}
        if(ready && (Speaking || reply.Length!=0 || actionTitle.Length!=0))InterruptSpeech();
        SignalSubmit();
        unreadReply=folded=halted=follow=false;
        actionTitle="正在处理";
        savedStart=savedLength=0;
        composing=expanded=false;
        if(!ready){
            queued=command;
            prompt.Clear();
            ResizeBar();
            if(session==null)StartCall();
            return;
        }
        history.AppendLine("\n你    "+command);
        prompt.Clear();
        reply="";
        session!.Submit(command);
        Status("处理中");
    }

    private async void StartCall()
    {
        if(session!=null)return;
        if(!available){Connect();return;}
        var source=session=new NativeSession();
        Status("正在连接…");
        source.Packet+=packet=>Dispatch(source,()=>Receive(packet));
        source.Closed+=reason=>Dispatch(source,()=>EndCall(reason));
        try{await source.ConnectAsync(recordVoice.Checked,followWindow.Checked && !preview && !replaying);}
        catch(Exception error){if(session==source)EndCall(error.Message);}
    }

    private void BeginMedia()
    {
        if(ready || session==null)return;
        connectedAt=Environment.TickCount64;
        ready=true;
        var source=session;
        if(preview || replaying)loudness=0;
        audio=new NativeAudio{Volume=loudness};
        audio.Level+=value=>Dispatch(source,()=>{if(microphone)UpdateLevel(value);});
        audio.Frame+=samples=>Dispatch(source,()=>{if(microphone)SendFrame(samples);});
        audio.BargeIn+=()=>Dispatch(source,()=>{if(microphone)InterruptSpeech();});
        audio.Failed+=error=>Dispatch(source,()=>EndCall(error.Message));
        pulse.Tick-=SilenceTick;
        pulse.Tick+=SilenceTick;
        pulse.Start();
        if(replaying)Status("聆听中");else ApplyMic();
        if(queued.Length==0)return;
        string first=queued;
        queued="";
        history.AppendLine("你    "+first);
        SignalSubmit();
        source.Submit(first);
        Status("处理中");
    }

    private void SilenceTick(object? sender,EventArgs args)
    {
        if(ready && !halted && !microphone && !replaying)SendFrame(silence);
    }

    private void SendFrame(byte[] samples)
    {
        try{session?.PushFrame(samples,vision.Capture());}
        catch(Exception error){SetMedia(""); ShowAnswer(error.Message); session?.PushFrame(samples);}
    }

    private void ToggleMic()
    {
        bool resume=ready && halted && acknowledgeInterrupts;
        folded=halted=false;
        microphone=!microphone;
        if(microphone && !approval)Collapse();
        if(!microphone)UpdateLevel(0);
        UpdateButton();
        if(ready)ApplyMic();
        else if(session==null && microphone)StartCall();
        if(resume && microphone)session?.Resume();
    }

    /// <summary>Silence output now. Leave the active tool, editor and microphone unchanged.</summary>
    private void InterruptSpeech()
    {
        if(!ready || halted)return;
        audio?.Interrupt();
        speechEnd=thoughtEnd=0;
        reply=actionTitle="";
        if(acknowledgeInterrupts)pendingBarges++;
        session?.Interrupt(false);
        Status(microphone?"聆听中":"已打断播报");
    }

    private void ApplyMic()
    {
        try{
            if(replaying)return;
            if(microphone)audio!.StartMicrophone();else audio!.StopMicrophone();
        }
        catch(Exception error){microphone=false; ShowAnswer("麦克风不可用，仍可打字。"+error.Message);}
        Status(microphone?"聆听中":"文字模式");
    }

    private void SetMedia(string mode)
    {
        if(mode!="" && !ready){ShowAnswer("请先发消息或开启语音，再选择视频源。");return;}
        if(mode!="" && MessageBox.Show(this,"通话期间将每秒向本机模型发送一张"+mode+"画面，继续吗？",
            "EIKO",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        try{
            if(mode!="" && observedView!="")session?.FollowWindow(false);
            if(mode=="主屏幕")vision.StartScreen();
            else if(mode=="摄像头")vision.StartCamera();
            else vision.Stop();
            media=mode;
        }
        catch(Exception error){vision.Stop();media="";ShowAnswer(error.Message);}
        Status(microphone?"聆听中":"文字模式");
    }

    private void Receive(JsonElement packet)
    {
        string type=packet.GetProperty("type").GetString()!;
        if(SkipInterruptedPacket(type))return;
        string text=packet.TryGetProperty("text",out var content)?content.GetString()??"":"";
        try{
            switch(type){
                case "view":
                    string mode=packet.GetProperty("mode").GetString()??"off";
                    observedView=mode switch{"foreground"=>"跟随窗口","window"=>"指定窗口",_=>""};
                    followWindow.Checked=mode=="foreground";
                    ResizeBar();
                    break;
                case "ready":
                    acknowledgeInterrupts=packet.TryGetProperty("interrupt_ack",out var support) && support.ValueKind==JsonValueKind.True;
                    BeginMedia();break;
                case "error":EndCall(text);break;
                case "status":Status(text);break;
                case "note":ShowAnswer(text);break;
                case "text":AppendReply(text);break;
                case "turn":EndTurn();break;
                case "listen":audio?.Interrupt();break;
                case "audio":PlayPacket(packet);break;
                case "task":HandleTask(packet);break;
                case "pointer":UpdatePicture(packet);break;
            }
        }catch(Exception error){EndCall("无法处理通话数据 · "+error.Message);}
    }

    /// <summary>Wait for ordered gateway barriers instead of masking speech for a fixed delay.</summary>
    private bool SkipInterruptedPacket(string type)
    {
        if(type=="interrupted"){pendingStops=Math.Max(0,pendingStops-1);return true;}
        if(type=="barged"){pendingBarges=Math.Max(0,pendingBarges-1);return true;}
        if(halted || pendingStops>0)return type is "audio" or "text" or "turn" or "pointer" or "status" or "note" or "listen";
        return pendingBarges>0 && type is "audio" or "text" or "turn" or "listen";
    }

    private void PlayPacket(JsonElement packet)
    {
        byte[] wav=packet.GetProperty("audio").GetBytesFromBase64();
        if(replaying) speechEnd=Math.Max(speechEnd,Environment.TickCount64)+Math.Max(0,wav.Length-44)/48;
        else if(!preview)audio?.Play(wav);
    }

    private void EndTurn()
    {
        thoughtEnd=0;
        reply=actionTitle="";
        Status(microphone?"聆听中":"文字模式");
        MaybeReopen();
    }

    private void MaybeReopen()
    {
        if(!reopen || approval || running.Count>0 || actionTitle.Length>0)return;
        reopen=false;
        if(!folded && Visible)OpenComposer();
    }

    private void AppendReply(string text)
    {
        if(reply.Length==0)history.Append("\nEIKO    ");
        thoughtEnd=0;
        history.Append(text);
        if(history.Length>64000)history.Remove(0,16000);
        reply+=text;
        if(!approval) {
            if(follow || (!microphone && running.Count==0)) ShowAnswer(reply);
            else {answer.Text=reply;Status("正在回答");}
        }
    }

    private void UpdatePicture(JsonElement packet)
    {
        using var stream=new MemoryStream(packet.GetProperty("image").GetBytesFromBase64());
        using var image=Image.FromStream(stream);
        var previous=picture.Image;
        picture.Image=new Bitmap(image);
        previous?.Dispose();
        px=packet.GetProperty("x").GetSingle();
        py=packet.GetProperty("y").GetSingle();
        expanded=follow || approval;
        ResizeBar();
        picture.Invalidate();
    }

    private void HandleTask(JsonElement packet)
    {
        string id=packet.GetProperty("id").GetString()!;
        string label=packet.GetProperty("label").GetString()!;
        string detail=packet.GetProperty("detail").GetString()!;
        string phase=packet.GetProperty("state").GetString()!;
        int stamp=packet.TryGetProperty("revision",out var number)?number.GetInt32():0;
        if(!TrackTask(id,label,phase,stamp))return;
        history.AppendLine("\n"+label+" · "+phase+"  "+detail);
        if(!follow && !approval && running.Count>0) expanded=false;
        if(phase=="approval"){
            proposal=id;
            revision=stamp;
            approval=true;expanded=true;
            answer.Text="请确认 · "+label+"\r\n"+detail;
            Status("等待确认");
            if(!Visible)tray.ShowBalloonTip(2500,"EIKO","操作等待确认，请打开命令条。",ToolTipIcon.Info);
            return;
        }
        if(approval && id!=proposal)return;
        approval=false;
        Status(label+" · "+(phase switch{"unverified"=>"待核实","state_changed"=>"状态已变","done"=>"完成","failed"=>"失败","cancelled"=>"已取消",_=>"执行中"}));
        if(phase=="failed" || follow)ShowAnswer(detail);
        else if(phase is "done" or "cancelled" or "unverified" or "state_changed")answer.Text=detail;
        MaybeReopen();
    }

    /// <summary>Reject callbacks from cancelled revisions while allowing earlier parallel jobs to finish.</summary>
    private bool TrackTask(string id,string label,string phase,int stamp)
    {
        highestRevision=Math.Max(highestRevision,stamp);
        if(halted || pendingStops>0 || (stamp>0 && stamp<=cancelledThrough)){
            cancelledThrough=Math.Max(cancelledThrough,stamp);
            if(phase=="approval")session?.Decide(id,stamp,false);
            return false;
        }
        if(taskRevisions.TryGetValue(id,out int active) && active>stamp)return false;
        if(phase is "pending" or "running" or "approval"){
            taskRevisions[id]=stamp;
            running[id]=label;
        }else{
            taskRevisions.Remove(id);
            running.Remove(id);
        }
        return true;
    }

    private void Decide(bool confirm)
    {
        if(!approval)return;
        approval=false;
        session?.Decide(proposal,revision,confirm);
        expanded=follow;
        Status(confirm?"已提交确认":"已请求取消");
    }

    private void StopAction()
    {
        bool focus=ContainsFocus;
        speechEnd=thoughtEnd=0;
        halted=true;
        observedView="";
        reopen=false;
        if(!ready)EndCall("已停止");
        else{
            audio?.Interrupt();
            audio?.StopMicrophone();
            mark.Level=0;
            vision.Stop();
            if(acknowledgeInterrupts)pendingStops++;
            session?.Interrupt(true);
        }
        cancelledThrough=highestRevision;
        taskRevisions.Clear();
        microphone=approval=expanded=follow=false;
        media=reply=queued=actionTitle="";
        running.Clear();
        ClearPicture();
        composing=focus;
        Status("已停止");
        if(focus && !preview)prompt.Focus();
    }

    private void ResetDesktop()
    {
        if(!ready || MessageBox.Show(this,"停止观察并解除窗口连接？已有应用保持打开，独立网页会关闭。","EIKO",
            MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        session?.ResetWorkspace();
        ClearPicture();
        approval=false;
        ShowAnswer("已请求解除窗口连接");
    }

    private void ClearPicture()
    {
        var old=picture.Image;
        picture.Image=null;
        old?.Dispose();
    }

    private void EndCall(string message)
    {
        pulse.Stop();
        observedView="";
        acknowledgeInterrupts=false;
        pendingStops=pendingBarges=highestRevision=cancelledThrough=0;
        taskRevisions.Clear();
        if(!quitting && queued.Length>0 && prompt.TextLength==0)prompt.Text=queued;
        speechEnd=thoughtEnd=0;
        ready=microphone=approval=expanded=follow=reopen=false;
        running.Clear();mark.Level=0;
        media=reply=queued=actionTitle="";
        var old=session;
        session=null;
        old?.Dispose();
        vision.Stop();
        audio?.Dispose();
        audio=null;
        ClearPicture();
        if(!quitting){Status(message);if(message.Length>0 && message!="已断开" && message!="已停止")ShowAnswer(message);}
    }
}
