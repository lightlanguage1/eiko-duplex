using System.Text.Json;

internal sealed partial class CommandBar
{
    /// <summary>Render the native controls offscreen, without opening a device.</summary>
    internal void CaptureStates()
    {
        if(!preview)throw new InvalidOperationException();
        Snapshot("idle");
        FoldOnBlur();
        WaitForMotion("foldIdle");
        Snapshot("rest");
        OpenComposer();
        WaitForMotion("unfoldIdle");
        OpenComposer();
        Snapshot("bar");
        prompt.Text="跨应用任务\r\n第二行";
        Collapse();
        OpenComposer();
        if(!prompt.Text.Contains("第二行"))throw new InvalidOperationException("Draft lost");
        prompt.Clear();
        Collapse();
        microphone=true;
        Status("正在连接");
        if(mark.Visible || go.Glyph!="spinner")throw new InvalidOperationException("Pending media");
        Snapshot("connecting");
        ready=true;
        previousVoice=true;
        Status("聆听中");
        Snapshot("listening");
        CheckMotion();
        CheckVoiceControls();
        ReplayTasks();
        VerifyApproval();
        EndCall("已断开");
        if(!prompt.Visible || stop.Visible || mark.Visible)throw new InvalidOperationException("Idle state");
    }

    private void CheckMotion()
    {
        HoverOrb(true);
        Snapshot("hover");
        HoverOrb(false);
        ready=true;
        int center=Left+Width/2;
        OpenComposer();
        WaitForMotion("expand");
        if(!prompt.Visible || go.Glyph!="wave" || progress.Visible)throw new InvalidOperationException("Voice input");
        Snapshot("voice-input");
        Collapse();
        WaitForMotion("shrink");
        if(!mark.Visible || Math.Abs(center-Left-Width/2)>1)throw new InvalidOperationException("Anchor drift");
    }

    private void WaitForMotion(string name)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        int count=0;
        while(motion.Enabled && clock.ElapsedMilliseconds<1200){
            Application.DoEvents();
            if(clock.ElapsedMilliseconds>=count*38 && count<6)Snapshot(name+count++);
            Thread.Sleep(5);
        }
        if(motion.Enabled || count<2)throw new InvalidOperationException($"No transition {name}, {count}, {clock.ElapsedMilliseconds}, {motion.Enabled}, {blend}");
    }

    private void CheckVoiceControls()
    {
        if(!mark.Visible || !state.Visible || !stop.Visible)throw new InvalidOperationException("Listening");
        OpenComposer();
        WaitForMotion("second");
        if(!go.Visible || !prompt.Visible || !stop.Visible)throw new InvalidOperationException("Expand");
        prompt.Text="保留的草稿";
        Collapse();
        WaitForMotion("return");
        stop.PerformClick();
        if(motion.Enabled)WaitForMotion("stop");
        if(!prompt.Visible || stop.Visible || microphone || prompt.Text!="保留的草稿")
            throw new InvalidOperationException("Stop to draft");
        prompt.Clear();
        halted=false;
        previousVoice=true;
        microphone=true;
        Collapse();
        Status("聆听中");
    }

    private void ReplayTasks()
    {
        var log=Path.Combine(AppContext.BaseDirectory,"native-voice.log");
        if(!File.Exists(log))log=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","desktop","native-voice.log"));
        if(File.Exists(log)){
            foreach(string line in File.ReadLines(log)){
                using var packet=JsonDocument.Parse(line);
                if(packet.RootElement.GetProperty("type").GetString()!="task")continue;
                HandleTask(packet.RootElement);
                if(running.Count>0)Snapshot("task");
            }
        }
        microphone=ready=false;
        Collapse();
        actionTitle="正在处理";
        Status("执行中");
        if(!state.Visible || !stop.Visible)throw new InvalidOperationException("Text progress");
        Snapshot("progress");
        actionTitle="";
    }

    private void VerifyApproval()
    {
        using var request=JsonDocument.Parse("""{"type":"task","id":"preview","label":"操作应用控件","state":"approval","detail":"测试预览，未执行","revision":1}""");
        HandleTask(request.RootElement);
        if(!allow.Visible || !deny.Visible || !approval) throw new InvalidOperationException("Missing approval");
        Snapshot("approval");
        deny.PerformClick();
        if(approval || allow.Visible)throw new InvalidOperationException("Stale approval");

    }

    /// <summary>Exercise the real text handler and callback path on an invisible STA form.</summary>
    internal void CheckTypedCommand()
    {
        if(!preview)throw new InvalidOperationException();
        available=true;
        OpenComposer();
        prompt.Text="请用中文简短回答，十七加二十五是多少？";
        HandleInput(prompt,new KeyEventArgs(Keys.Control | Keys.Enter));
        if(!state.Visible || !stop.Visible) throw new InvalidOperationException("Missing pending status");
        long timeout=Environment.TickCount64+30000;
        while(Environment.TickCount64<timeout && (reopen || !expanded)){
            Application.DoEvents();
            Thread.Sleep(12);
        }
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"native-test.txt"),answer.Text);
        if(!ready || !expanded || !composing || reopen || !answer.Visible || !prompt.Visible)
            throw new InvalidOperationException("Real turn did not finish: "+answer.Text);
        Snapshot("reply");
        EndCall("已断开");
    }

    private void Snapshot(string name)
    {
        var frame=renderer.Render(ClientSize,PaintFrame);
        frame.Save(Path.Combine(AppContext.BaseDirectory,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
    }
}
