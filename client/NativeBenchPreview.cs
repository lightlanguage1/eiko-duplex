using System.Drawing.Drawing2D;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;

/// <summary>One observed response per turn and layer. O(turns × layers) data; no synthetic samples.</summary>
internal sealed class NativeExperimentPreview:UserControl
{
    private sealed record Row(long Turn,double[] Values,JsonObject Raw);
    private static readonly Color Ink=Color.FromArgb(244,241,235),Accent=Color.FromArgb(255,97,61),
        Background=Color.FromArgb(16,17,19),Subtle=Color.FromArgb(170,169,175),Divider=Color.FromArgb(51,51,55);
    private static readonly HttpClient Api=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){
        BaseAddress=new Uri(WorkspacePaths.Bench+"api/"),Timeout=TimeSpan.FromSeconds(15)};
    private readonly CancellationTokenSource closing=new();
    private readonly System.Windows.Forms.Timer playback=new(){Interval=450};
    private readonly System.Windows.Forms.Timer refresh=new(){Interval=5000};
    private readonly Button play=ButtonFor("▶",52),mode=ButtonFor("实验曲线",104),raw=ButtonFor("原始记录",104);
    private readonly Label caption=MakeLabel("正在读取实验记录",9,Subtle),heading=MakeLabel("记忆状态变化",16,Ink),
        reading=MakeLabel("",10,Ink),progress=MakeLabel("",11,Ink),notes=MakeLabel("",9,Subtle);
    private readonly Panel rawHost=new(){Visible=false,Dock=DockStyle.Fill,BackColor=Background};
    private readonly System.Windows.Forms.Timer pulse=new(){Interval=24};
    private long cursorMoved;
    private int pointed=-1;
    private readonly Surface chart=new(){Dock=DockStyle.Fill},scrub=new(){Dock=DockStyle.Fill,Cursor=Cursors.Hand};
    private readonly RichTextBox json=new(){ReadOnly=true,DetectUrls=false,WordWrap=true,BorderStyle=BorderStyle.None,
        Dock=DockStyle.Fill,BackColor=Background,ForeColor=Ink,Font=new Font("Consolas",10)};
    private Row[] samples=[];
    private int current,layer;
    private double peak;
    private bool loading,showRaw;
    private string? lastVersion;
    internal bool Ready=>samples.Length>0;
    internal int TurnCount=>samples.Length;
    internal int LayerCount=>Ready?samples[current].Values.Length:0;
    private sealed class Surface:Panel {internal Surface(){DoubleBuffered=ResizeRedraw=true;}}

    internal NativeExperimentPreview(Action expand)
    {
        BackColor=Background;ForeColor=Ink;Font=new Font("Microsoft YaHei UI",10);Dock=DockStyle.Fill;
        Padding=new Padding(19,8,19,12);
        rawHost.Controls.Add(json);
        StudioScroll.Attach(json);
        Controls.AddRange([chart,rawHost,heading,caption,Toolbar(expand),Transport(),Footer(expand)]);
        pulse.Tick+=(_,_)=>{
            if(Environment.TickCount64-cursorMoved>=270||!Visible||showRaw)pulse.Stop();
            chart.Invalidate();
        };
        chart.Paint+=(_,e)=>DrawChart(e.Graphics);
        scrub.Paint+=(_,e)=>DrawBar(e.Graphics);
        scrub.MouseDown+=(_,e)=>Scrub(e.X);
        scrub.MouseMove+=(_,e)=>{
            if(e.Button==MouseButtons.Left)Scrub(e.X);
            else if(Ready){pointed=ScrubIndex(e.X);scrub.Invalidate();}
        };
        scrub.MouseLeave+=(_,_)=>{pointed=-1;scrub.Invalidate();};
        scrub.MouseWheel+=(_,e)=>{Pause();SelectTurn(current+Math.Sign(e.Delta));};
        chart.MouseMove+=(_,e)=>{if(Ready)SelectLayer(e.X);};
        chart.MouseClick+=(_,e)=>{if(Ready)PickTurn(e.Location);};
        playback.Tick+=(_,_)=>SelectTurn(current+1);
        refresh.Tick+=async (_,_)=>{if(Visible)await LoadAsync();};
        VisibleChanged+=(_,_)=>{if(!Visible){Pause();pulse.Stop();}};
        Disposed+=(_,_)=>{pulse.Dispose();playback.Dispose();refresh.Dispose();closing.Cancel();closing.Dispose();};
    }

    private static Button ButtonFor(string text,int width)
    {
        var button=new StudioButton{Text=text,Width=width,FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(27,28,32),
            ForeColor=Ink,Cursor=Cursors.Hand,Dock=DockStyle.Left,Margin=Padding.Empty};
        button.FlatAppearance.BorderSize=0;
        return button;
    }

    private static Label MakeLabel(string text,float size,Color color)=>new(){Text=text,Dock=DockStyle.Top,
        Height=size>=14?43:31,TextAlign=ContentAlignment.MiddleLeft,ForeColor=color,AutoEllipsis=true,
        Font=new Font("Microsoft YaHei UI",size,size>=14?FontStyle.Bold:FontStyle.Regular)};

    private Control Toolbar(Action expand)
    {
        var bar=new Panel{Height=54,Dock=DockStyle.Top,Padding=new Padding(0,4,0,12)};
        mode.BackColor=Accent;
        mode.Click+=(_,_)=>ChangeMode(false);
        raw.Click+=(_,_)=>ChangeMode(true);
        var open=ButtonFor("展开 ↗",75);open.Dock=DockStyle.Right;open.Click+=(_,_)=>expand();
        bar.Controls.AddRange([open,raw,new Panel{Width=6,Dock=DockStyle.Left},mode]);
        bar.Paint+=(_,e)=>{using var line=new Pen(Divider);e.Graphics.DrawLine(line,0,bar.Height-2,bar.Width,bar.Height-2);};
        return bar;
    }

    private Control Transport()
    {
        var row=new Panel{Dock=DockStyle.Bottom,Height=54,Padding=new Padding(0,10,0,8)};
        reading.Dock=DockStyle.Left;reading.Width=106;reading.TextAlign=ContentAlignment.MiddleCenter;
        row.Controls.AddRange([scrub,reading,play]);
        play.Click+=(_,_)=>{
            if(TurnCount<2 || playback.Enabled){Pause();return;}
            if(current==TurnCount-1)SelectTurn(0);
            play.Text="Ⅱ";playback.Start();
        };
        return row;
    }

    private Control Footer(Action expand)
    {
        var section=new Panel{Dock=DockStyle.Bottom,Height=147,Padding=new Padding(0,10,0,0)};
        var bar=new Panel{Dock=DockStyle.Bottom,Height=36};
        var open=ButtonFor("打开工作台   ↗",140);
        open.Dock=DockStyle.Right;open.Click+=(_,_)=>expand();
        var reload=ButtonFor("刷新",65);reload.Click+=async (_,_)=>await LoadAsync();
        bar.Controls.AddRange([open,reload]);
        notes.Dock=DockStyle.Fill;
        section.Controls.AddRange([notes,progress,bar]);
        section.Paint+=(_,e)=>{using var line=new Pen(Divider);e.Graphics.DrawLine(line,0,1,section.Width,1);};
        return section;
    }

    internal async Task LoadAsync()
    {
        if(loading||IsDisposed)return;
        loading=true;
        try{
            await WorkspacePaths.EnsureBench();
            if(IsDisposed)return;
            var record=await Api.GetFromJsonAsync<JsonObject>("chat/status",closing.Token)??throw new IOException("状态为空");
            string stamp=$"{record["run_id"]}/{record["last_event_at"]}/{record["completed_turns"]}";
            if(stamp!=lastVersion || !Ready)await LoadSeries(stamp);
            if(IsDisposed)return;
            DisplayStatus(record);
        }
        catch(Exception error)when(!IsDisposed){caption.Text="读取失败";notes.Text=error.Message;refresh.Stop();}
        catch(Exception)when(IsDisposed){}
        finally{loading=false;}
    }

    private async Task LoadSeries(string stamp)
    {
        var rows=await NativeBench.ReadTurns(closing.Token);
        if(IsDisposed)return;
        samples=rows.OfType<JsonObject>().Select(ParseRow).OfType<Row>().ToArray();
        peak=samples.SelectMany(row=>row.Values).DefaultIfEmpty(0).Max();
        lastVersion=stamp;
        pointed=-1;
        if(!Ready){Pause();chart.Invalidate();json.Clear();reading.Text="—";scrub.Invalidate();return;}
        SelectTurn(samples.Length-1);
        layer=Array.IndexOf(samples[current].Values,samples[current].Values.Max());
        UpdateChart();
    }

    private static Row? ParseRow(JsonObject row)
    {
        if(row["answer"]?["reader_receipt"]?["first_read"] is not JsonArray values || values.Count<2)return null;
        var norms=new List<double>();
        foreach(var point in values){
            if(point?["F_response_norm"] is not JsonValue norm || !norm.TryGetValue<double>(out double value)
                || !double.IsFinite(value))return null;
            norms.Add(value);
        }
        if(!long.TryParse(row["revision_after"]?.ToString(),out long turn))return null;
        return new Row(turn,norms.ToArray(),row);
    }

    private void DisplayStatus(JsonObject record)
    {
        bool live=record["process"]?["running"]?.ToString()=="true";
        refresh.Enabled=live;
        mode.Text=live?"实时实验":"实验回放";
        caption.Text=$"{(live?"实时":"快照")}    /    读取响应 F    ·    {TurnCount} 轮    ×    {LayerCount} 层";
        progress.Text=$"执行进度    {record["completed_turns"]} / {record["total_turns"]} 轮";
        notes.Text=$"写入 {record["write_count"]} 次     ·     冷读 {record["evaluation"]?["completed"]??0} 题\n"+
            (Ready?"拖动滑块回放轮次，移动指针查看每层读出范数。":"还没有可用的逐层读出记录。");
    }

    private void Pause(){playback.Stop();play.Text="▶";}
    private int ScrubIndex(int x)
    {
        double fraction=Math.Clamp((x-8d)/Math.Max(1,scrub.Width-16),0,1);
        return (int)Math.Round(fraction*(TurnCount-1));
    }

    private void Scrub(int x)
    {
        Pause();
        pointed=-1;
        int target=ScrubIndex(x);
        if(target!=current)SelectTurn(target);
    }

    internal event Action? Moved;
    internal void MoveCursor(int turn,int selectedLayer)
    {
        if(turn<1||turn>TurnCount || selectedLayer<1 || selectedLayer>samples[turn-1].Values.Length)
            throw new ArgumentOutOfRangeException(nameof(turn),"轮次或层号超出实测范围");
        Pause();
        layer=selectedLayer-1;
        SelectTurn(turn-1);
    }
    internal int SelectedTurn=>current+1;
    internal int SelectedLayer=>layer+1;
    internal double Value=>samples[current].Values[layer];
    internal double Minimum=>samples[current].Values.Min();
    internal double Maximum=>samples[current].Values.Max();
    internal string Question=>samples[current].Raw["user_text"]?.ToString()??"";
    internal string Answer=>samples[current].Raw["answer"]?["text"]?.ToString()??"";
    private void SelectTurn(int index)
    {
        if(!Ready)return;
        current=Math.Clamp(index,0,TurnCount-1);
        if(current==TurnCount-1)Pause();
        layer=Math.Min(layer,LayerCount-1);
        reading.Text=$"{current+1} / {TurnCount}";
        UpdateChart();
    }

    private void UpdateChart()
    {
        MarkCursor();scrub.Invalidate();Moved?.Invoke();
        if(showRaw&&Ready)json.Text=samples[current].Raw.ToJsonString(new JsonSerializerOptions{
            WriteIndented=true,Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
    }

    private void ChangeMode(bool source)
    {
        Pause();showRaw=source;
        raw.BackColor=source?Accent:Color.FromArgb(27,28,32);
        mode.BackColor=source?Color.FromArgb(27,28,32):Accent;
        chart.Visible=!source;rawHost.Visible=source;
        heading.Text=source?"当前轮次原始记录":"记忆状态变化";
        UpdateChart();
    }

    private void MarkCursor()
    {
        cursorMoved=Environment.TickCount64;
        if(Visible&&!showRaw&&SystemInformation.IsMenuAnimationEnabled)pulse.Start();
        chart.Invalidate();
    }

    internal async Task CheckPlaybackAsync()
    {
        if(!Ready||TurnCount<3)throw new IOException("本次回放需要至少三轮数据");
        int turn=SelectedTurn,chosen=SelectedLayer;
        raw.PerformClick();
        if(!showRaw||!json.Visible||!json.Text.Contains("reader_receipt"))throw new IOException("未展开原始读出");
        mode.PerformClick();
        if(showRaw||!chart.Visible)throw new IOException("未恢复曲线");
        Scrub(0);play.PerformClick();
        for(int i=0;i<35&&SelectedTurn==1;i++)await Task.Delay(40);
        if(!playback.Enabled||SelectedTurn==1)throw new IOException("回放未推进");
        play.PerformClick();
        if(playback.Enabled)throw new IOException("回放未暂停");
        Scrub(scrub.Width);
        if(SelectedTurn!=TurnCount)throw new IOException("未到最后一轮");
        MoveCursor(turn,chosen);
    }

    private void DrawBar(Graphics canvas)
    {
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        var x=8+(scrub.Width-16)*current/Math.Max(1,TurnCount-1);
        int y=scrub.Height/2;
        using var line=new Pen(Divider,4);
        canvas.DrawLine(line,8,y,scrub.Width-8,y);
        if(!Ready)return;
        line.Color=Accent;
        canvas.DrawLine(line,8,y,x,y);
        if(pointed>=0&&pointed!=current){
            int marker=8+(scrub.Width-16)*pointed/Math.Max(1,TurnCount-1);
            canvas.FillEllipse(Brushes.LightGray,marker-4,y-4,8,8);
        }
        canvas.FillEllipse(Brushes.White,x-7,y-7,14,14);
        using var fill=new SolidBrush(Accent);canvas.FillEllipse(fill,x-5,y-5,10,10);
    }

    private PointF Position(int index,int sample)
    {
        float fraction=index/(float)Math.Max(1,TurnCount-1);
        var values=samples[index].Values;
        float x=20+(chart.Width-40)*(.82f*sample/(values.Length-1)+.18f*fraction);
        float magnitude=(float)(values[sample]/Math.Max(1e-12,peak));
        float y=chart.Height-38-(chart.Height-95)*(.61f*fraction+.39f*magnitude);
        return new PointF(x,y);
    }

    private void SelectLayer(int x)
    {
        var best=Enumerable.Range(0,LayerCount).MinBy(i=>Math.Abs(Position(current,i).X-x));
        if(best!=layer){layer=best;MarkCursor();Moved?.Invoke();}
    }

    private void PickTurn(Point point)
    {
        Pause();
        int nearest=Enumerable.Range(0,TurnCount).MinBy(i=>Enumerable.Range(0,samples[i].Values.Length)
            .Min(j=>Math.Abs(Position(i,j).X-point.X)+Math.Abs(Position(i,j).Y-point.Y)));
        SelectTurn(nearest);SelectLayer(point.X);
    }

    private void DrawChart(Graphics canvas)
    {
        if(!Ready||chart.Height<105||chart.Width<130)return;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        using var line=new Pen(Color.FromArgb(147,174,172,176),1);
        for(int i=TurnCount-1;i>=0;i--)if(i!=current)DrawSeries(canvas,line,i);
        using var glow=new Pen(Color.FromArgb(45,Accent),6);
        DrawSeries(canvas,glow,current);
        using var focus=new Pen(Accent,2.1f);
        DrawSeries(canvas,focus,current);
        var point=Position(current,layer);
        line.Color=Accent;
        canvas.DrawLine(line,point.X,31,point.X,chart.Height-32);
        if(pulse.Enabled){
            float fraction=Math.Clamp((Environment.TickCount64-cursorMoved)/270f,0,1);
            float radius=6+12*fraction;
            using var ring=new Pen(Color.FromArgb((int)(220*(1-fraction)),Accent),1.7f);
            canvas.DrawEllipse(ring,point.X-radius,point.Y-radius,2*radius,2*radius);
        }
        canvas.FillEllipse(Brushes.White,point.X-5,point.Y-5,10,10);
        using var dot=new SolidBrush(Accent);
        canvas.FillEllipse(dot,point.X-3,point.Y-3,6,6);
        for(int i=0;i<=4;i++){
            int column=(int)Math.Round((LayerCount-1)*i/4d);
            var x=Position(current,column).X;
            TextRenderer.DrawText(canvas,(column+1).ToString("00"),Font,new Point((int)x-12,chart.Height-26),Subtle);
        }
        var row=samples[current];
        TextRenderer.DrawText(canvas,$"第 {row.Turn} 轮    /    第 {layer+1} 层    ·    {row.Values[layer]:G5}",Font,new Point(0,3),Accent);
    }

    private void DrawSeries(Graphics canvas,Pen line,int index)
    {
        var points=Enumerable.Range(0,samples[index].Values.Length).Select(j=>Position(index,j)).ToArray();
        canvas.DrawLines(line,points);
    }
}
