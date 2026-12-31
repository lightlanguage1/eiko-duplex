/// <summary>Exercise real WinForms controls in isolation. No user input or model launch.</summary>
internal sealed partial class WorkspaceHome
{
    internal static int Verify()
    {
        int result=1;
        using var form=new WorkspaceHome(()=>{},()=>{},true){Opacity=0,ShowInTaskbar=false};
        form.Shown+=async (_,_)=>{
            try
            {
                await form.CheckViews().WaitAsync(TimeSpan.FromSeconds(100));
                result=0;
            }
            catch(Exception error){Report(error.ToString());}
            finally{form.Close();}
        };
        Application.Run(form);
        return result;
    }

    private static void Report(string message)
    {
        var folder=Environment.GetEnvironmentVariable("EIKO_VERIFY_DIR");
        if(!string.IsNullOrEmpty(folder))File.AppendAllText(Path.Combine(folder,"workspace-check.log"),message+"\n");
    }

    private async Task CheckViews()
    {
        if(Environment.GetEnvironmentVariable("EIKO_VERIFY_SCOPE")=="portable"){
            if(WorkspacePaths.HasResearch)throw new IOException("Expected standalone mode");
            await SwitchPage("bench");
            ((NativeBench)current!).CheckCale();
            await SwitchPage("mathlab");
            var chart=(NativeMath)current!;
            for(int i=0;i<4;i++){chart.Choose(i);Report(chart.Metric);}
            Report("PASS standalone Cale and math");
            return;
        }
        if(Environment.GetEnvironmentVariable("EIKO_VERIFY_SCOPE")=="transitions"){
            await SwitchPage("bench");
            var console=(NativeBench)current!;
            await console.SelectTab(6);
            await console.VerifyDetailsMotion();
            await console.SelectTab(3);
            await console.SelectTab(1);
            await console.SelectTab(6);
            await CapturePage("bench6");
            Report("PASS detail interrupt and fast navigation");
            return;
        }
        StudioScroll.VerifyScroll();
        Report("PASS native scroll / selection / resize");
        await SwitchPage("start");
        await CapturePage("start");
        await VerifyAnimatedSurfaces();
        if(Environment.GetEnvironmentVariable("EIKO_VERIFY_SCOPE")=="motion")return;
        await SwitchPage("chat");
        if(chat is not {Ready:true})throw new IOException("Local model list missing");
        await CapturePage("chat");
        Report("Thread records "+await chat.CheckRecords());
        var opening=chat.OpenThreadsAsync();
        await CaptureMotion("threads-opening",true);
        await opening;
        if(!chat.ThreadDrawerOpen)throw new IOException("Native history did not open");
        Report("Visible threads: "+chat.ThreadRows);
        await CapturePage("threads");
        chat.CloseThreads();
        await CaptureMotion("threads-closing",false);
        await CapturePage("threads-closed");
        if(chat.ThreadDrawerOpen||chat.HistoryProgress!=0)throw new IOException("History did not close");
        await CheckRapidInput(chat);
        if(Environment.GetEnvironmentVariable("EIKO_VERIFY_SCOPE")=="history"){
            await SwitchPage("bench");
            await CheckPresentation((NativeBench)current!);
            return;
        }
        await SetPanel("experiment");
        if(experiment is not {Ready:true})throw new IOException("Missing experiment records");
        experiment.MoveCursor(1,1);
        Report("Turn 1 layer 1 = "+experiment.Value);
        experiment.MoveCursor(experiment.TurnCount,Math.Min(15,experiment.LayerCount));
        Report("Last turn selected layer = "+experiment.Value);
        await CapturePage("experiment");
        await experiment.CheckPlaybackAsync();
        Report("PASS chart replay / scrub / pause / raw");
        Report($"Observed {experiment?.TurnCount} turns × {experiment?.LayerCount} layers");
        await SetPanel("paper");
        await reading!.CheckPaperAsync();
        await CapturePage("narrow");
        await SetPanel("");
        foreach(string key in new[]{"shelf","home","journal"}){
            await SwitchPage(key);
            if(current is not NativeLibrary {Ready:true} library)throw new IOException(key);
            await CapturePage(key);
            if(key!="shelf")continue;
            await library.CheckPaperAsync();
            await CapturePage("paper");
        }
        await CheckTools();
        await SwitchPage("bench");
        var bench=(NativeBench)current!;
        for(int i=0;i<7;i++){
            if(i>0)await bench.SelectTab(i);
            if(i==6){
                bench.CheckCale();
                await bench.VerifyDetailsMotion();
                Report("PASS Cale examples / collision / JSON / interrupt detail transition");
            }
            if(i==4)await CheckPresentation(bench);
            if(i==5){bench.CheckCanvasControls();Report("PASS canvas zoom / connection cancel");}
            await CapturePage("bench"+i);
        }
        if(!bench.Ready)throw new IOException("Experiment status missing");
        await SwitchPage("chat");
        await SwitchPage("voice");
        if(current is not NativeVoice {MicOn:false,IsLive:false})throw new IOException("Unexpected audio");
        await ((NativeVoice)current!).CheckInteractionAsync();
        Report("PASS voice hover / pressed / idle");
        await CapturePage("voice");
        await SwitchPage("computer");
        if(current is not NativeComputer {MicOn:false,IsLive:false})throw new IOException("Unexpected desktop actions");
        await ((NativeComputer)current!).CheckInteractionAsync();
        Report("PASS desktop log / tasks / idle");
        await CapturePage("computer");
        await SwitchPage("chat");
        if(current!=split || views.Count!=9)throw new IOException("Navigation state lost");
        if(AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.FullName!.Contains("WebView")))throw new IOException("Embedded browser dependency");
        Report("PASS native model list, library, PDF, map, journal, CPU, Rust, seven panels, retention");
    }

    private async Task VerifyAnimatedSurfaces()
    {
        var hero=chat!.hero;
        hero.PointAt(new Point(4*hero.Width/5,hero.Height/3));
        await Measure("home-hover",hero.Pulse);
        if(hero.Energy<.6f)throw new IOException("首页悬停未激活");
        hero.PointAt(null);
        await Measure("home-leave",hero.Pulse);
        if(hero.Energy>.27f)throw new IOException("首页悬停未还原");
        await SwitchPage("voice");
        await Task.Delay(95);
        if(hero.Pulse.Running)throw new IOException("首页不可见时仍在刷新");
        var ring=((NativeVoice)current!).field;
        await Measure("ring-idle",ring.Pulse);
        ring.PointAt(new Point(ring.Width*3/4,ring.Height/4));
        await Measure("ring-hover",ring.Pulse);
        if(ring.Attraction<.9f)throw new IOException("悬停未激活");
        ring.Ripple(new Point(ring.Width*3/4,ring.Height/4));
        await Task.Delay(170);
        if(ring.WaveAge is <=0 or >=1.3f || ((NativeVoice)current!).MicOn)throw new IOException("声环涟漪响应错误");
        DrawCurrent("ring-ripple");
        ring.PointAt(null);
        await Measure("ring-leave",ring.Pulse);
        if(ring.Attraction>.04f)throw new IOException("离开后未恢复");
        await SwitchPage("chat");
        await Task.Delay(95);
        Report($"after switch page={selected} visible={ring.Visible} timer={ring.Pulse.Running}");
        if(ring.Pulse.Running)throw new IOException("声环不可见时仍在刷新");
        Report("PASS motion / hide / return");
    }

    private async Task Measure(string label,FramePulse pulse)
    {
        await Task.Delay(300);
        pulse.Reset();
        await Task.Delay(2200);
        var reading=pulse.Sample();
        Report($"{label} frames={reading.frames} fps={reading.fps} p95ms={reading.p95ms}");
        if(reading.frames<3)throw new IOException("没有连续绘制 "+label);
        DrawCurrent(label);
    }

    private async Task CheckRapidInput(NativeChat page)
    {
        await page.OpenThreadsAsync();
        page.CloseThreads();
        await page.OpenThreadsAsync();
        await Task.Delay(300);
        if(!page.ThreadDrawerOpen||page.HistoryProgress!=1)throw new IOException("会话快速开关失败");
        page.CloseThreads();
        await Task.Delay(210);
        page.ToggleModelMenu(true);
        await CapturePage("menu");
        page.ToggleModelMenu(false);
        await Task.Delay(170);
        Report("PASS rapid reverse / model panel");
    }

    private async Task CheckPresentation(NativeBench bench)
    {
        await bench.SelectTab(4);
        var folder=Path.Combine(WorkspacePaths.Project,"reports");
        const string name="local_chat_kv_20261229.md";
        if(File.Exists(Path.Combine(folder,name))){
            int tables=await bench.CheckReportAsync(name);
            Report($"Report {name}: {tables} tables");
            await bench.CheckReportControlsAsync();
            Report("PASS source / rendered / table / top");
        }
        await CapturePage("report");
        var saved=ClientSize;
        ClientSize=new(1030,692);
        await CapturePage("compact");
        ClientSize=saved;
        Report("PASS native history and report");
    }

    private async Task CheckTools()
    {
        await SwitchPage("lab");
        var lab=(NativeCases)current!;
        await lab.RunExample();
        await CapturePage("lab");
        if(!lab.HasResult)throw new IOException("CPU example failed");
        Report("Examples "+lab.Count);
        await SwitchPage("mathlab");
        var math=(NativeMath)current!;
        for(int i=0;i<4;i++){math.Choose(i);Report(math.Metric);}
        math.Choose(2);
        await CapturePage("mathlab");
    }

    private async Task CaptureMotion(string name,bool opening)
    {
        float initial=opening?0:1;
        for(int i=0;i<30 && chat!.HistoryProgress==initial;i++)await Task.Delay(8);
        Report(name+" fraction "+chat!.HistoryProgress);
        DrawCurrent(name);
    }

    private async Task CapturePage(string name)
    {
        await Task.Delay(270);
        DrawCurrent(name);
    }

    private void DrawCurrent(string name)
    {
        Report(name+" "+current!.GetType().Name+" "+current.Size);
        string? folder=Environment.GetEnvironmentVariable("EIKO_VERIFY_DIR");
        if(string.IsNullOrEmpty(folder))return;
        using var bitmap=new Bitmap(Width,Height);
        DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));
        bitmap.Save(Path.Combine(folder,name+".png"));
    }
}


internal sealed partial class NativeChat
{
    internal async Task<int> CheckRecords()
    {
        var records=(await Request("threads?q="))["threads"]!.AsArray();
        if(records.Count>0){
            var record=(await Request("threads/"+records[0]!["id"])).AsObject();
            Restore(record);
            if(turns.Count>0 && transcript.TextLength==0)throw new IOException("History view empty");
            Restore(new());
        }
        return records.Count;
    }
}

internal sealed partial class NativeBench
{
    internal async Task VerifyDetailsMotion()
    {
        Details("原始数据",raw[6]);
        await Task.Delay(68);
        CloseDetails();
        await Task.Delay(230);
        if(detailPanel!=null)throw new IOException("关闭详情未完成");
        Details("原始数据",raw[6]);
        await Task.Delay(225);
        if(detailPanel?.Dock!=DockStyle.Fill)throw new IOException("面板没有归位");
        CloseDetails();
        await Task.Delay(45);
        Details("原始数据",raw[6]);
        await Task.Delay(255);
        if(detailPanel?.Visible!=true)throw new IOException("快速重新打开失败");
        DismissDetails();
    }
}
