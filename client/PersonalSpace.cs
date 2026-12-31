using System.Drawing.Drawing2D;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net.Http.Json;

internal sealed record RecentRecord(string Type,string Title,string Key,DateTimeOffset Stamp,int Page=0)
{
    private static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EIKO");
    private static readonly string Address=Path.Combine(Folder,"recent-document.json");
    internal static void Write(int number,int page,string title)
    {
        Directory.CreateDirectory(Folder);
        var entry=new RecentRecord("资料",title,number.ToString(),DateTimeOffset.Now,page);
        File.WriteAllText(Address,JsonSerializer.Serialize(entry));
    }
    internal static RecentRecord? Last()
    {
        try{return File.Exists(Address)?JsonSerializer.Deserialize<RecentRecord>(File.ReadAllText(Address)):null;}
        catch(Exception error) when(error is IOException or JsonException or UnauthorizedAccessException){return null;}
    }
    internal string When(){
        var local=Stamp.LocalDateTime;
        return (DateTime.Today-local.Date).Days switch{0=>local.ToString("HH:mm"),1=>"昨天 "+local.ToString("HH:mm"),_=>local.ToString("MM-dd  HH:mm")};
    }
}

internal sealed partial class NativeChat
{
    private static readonly HttpClient Local=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(3)};
    internal async Task RefreshRecent()
    {
        var entries=new List<RecentRecord>();
        if(RecentRecord.Last() is {} last)entries.Add(last);
        try{
            var records=(await Request("threads?q="))["threads"]!.AsArray();
            foreach(var row in records.OfType<JsonObject>()){
                if(!DateTimeOffset.TryParse(row["updated"]?.ToString(),out var time))continue;
                string kind=(int)row["count"]!>0?"对话":"草稿";
                entries.Add(new(kind,row["title"]!.ToString(),row["id"]!.ToString(),time));
            }
            var lab=await Local.GetFromJsonAsync<JsonObject>(WorkspacePaths.Bench+"api/chat/status");
            if(lab?["completed_turns"] is JsonNode count && double.TryParse(lab["last_event_at"]?.ToString(),out var seconds)){
                entries.Add(new("实验","多轮记忆验证   /   "+lab["run_id"],"bench",DateTimeOffset.FromUnixTimeSeconds((long)seconds)));
                if(!IsDisposed)hero.SetRun(count.ToString(),lab["state"]?.ToString()=="completed");
            }
        }catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or IOException or JsonException){
            if(!IsDisposed)hero.SetRun("",false);
        }
        if(!IsDisposed)recent.UpdateRecords(entries.OrderByDescending(entry=>entry.Stamp).ToList());
    }

    private async void OpenRecord(RecentRecord? entry)
    {
        if(entry==null){Navigate?.Invoke("bench");return;}
        if(entry.Type=="实验"){Navigate?.Invoke("experiment");return;}
        if(entry.Type=="资料"){Navigate?.Invoke("doc:"+entry.Key+":"+entry.Page);return;}
        await Run(async()=>{await OpenThread(entry.Key);Navigate?.Invoke("chat");});
    }
    internal async Task OpenThread(string key)
    {
        var id=Guid.Parse(key);
        await SaveDraft();
        Restore((await Request("threads/"+id)).AsObject());
    }
}

internal sealed class RecentList:Panel
{
    internal event Action<RecentRecord?>? Open;
    internal List<RecentRecord> Entries{get;private set;}=[];
    private int hover=-1;
    private readonly StudioMotion[] accents;
    internal RecentList()
    {
        BackColor=Studio.Black;DoubleBuffered=ResizeRedraw=true;TabStop=true;
        accents=Enumerable.Range(0,3).Select(index=>new StudioMotion(this,
            _=>Invalidate(new Rectangle(0,Header+index*Row,Width,Row)))).ToArray();
        MouseLeave+=(_,_)=>Highlight(-1);
        MouseMove+=(_,e)=>Highlight(e.Y<Header?(e.X>Width-112*DeviceDpi/96?-2:-1):(e.Y-Header)/Row);
        MouseClick+=(_,e)=>{if(e.Button==MouseButtons.Left)ActivateRow();};
        KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Enter)ActivateRow();
            if(e.KeyCode is Keys.Down or Keys.Up)Highlight(Math.Clamp(hover+(e.KeyCode==Keys.Down?1:-1),0,2));
        };
    }
    internal event Action? More;
    internal void UpdateRecords(List<RecentRecord> rows){Entries=rows;Invalidate();}
    private int Header=>Math.Min(60,Height/4);
    private int Row=>Math.Clamp((Height-Header)/3,30,62*DeviceDpi/96);
    private void ActivateRow(){
        if(hover==-2)More?.Invoke();
        else if(hover>=0 && hover<Math.Min(3,Entries.Count))Open?.Invoke(Entries[hover]);
    }
    private void Highlight(int next){
        if(hover==next)return;
        for(int i=0;i<accents.Length;i++)
            if(i==hover||i==next)accents[i].Go(i==next?1:0,i==next?155:265);
        hover=next;Cursor=hover==-2||hover>=0&&hover<Math.Min(3,Entries.Count)?Cursors.Hand:Cursors.Default;Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var canvas=e.Graphics;float s=DeviceDpi/96f;
        Studio.Label(canvas,"最近打开",new(2,0,Width,Header),19*s,Studio.Text,FontStyle.Bold);
        Studio.Label(canvas,"全部历史    ↗",new(0,0,Width-5,Header),14*s,hover==-2?Studio.Orange:Studio.Quiet,FontStyle.Regular,TextFormatFlags.Right);
        if(Entries.Count==0)Studio.Label(canvas,"对话、论文与实验记录会在这里出现",new(4,Header,Width,Row),14*s,Studio.Quiet);
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        for(int i=0;i<Math.Min(3,Entries.Count);i++)DrawRecord(canvas,i,s);
    }

    private void DrawRecord(Graphics canvas,int index,float scale)
    {
        var entry=Entries[index];
        int top=Header+Row*index;
        float amount=accents[index].Value;
        int shift=(int)(amount*8*scale),size=Math.Min(Row-6,(int)(32*scale));
        var ink=StudioMotion.Mix(Studio.Text,Color.White,amount);
        var iconInk=StudioMotion.Mix(Studio.Quiet,Studio.Orange,amount);
        using var background=new SolidBrush(StudioMotion.Mix(Studio.Black,Studio.Surface,amount));
        using var chip=new SolidBrush(StudioMotion.Mix(Studio.Surface,Color.FromArgb(72,40,31),amount));
        using var line=new Pen(Color.FromArgb(36,180,181,192));
        canvas.FillRoundedRectangle(background,new Rectangle(0,top+2,Width,Row-4),new Size(9,9));
        canvas.FillRoundedRectangle(chip,new Rectangle(10+shift,top+(Row-size)/2,size,size),new Size(7,7));
        string icon=entry.Type switch{"实验"=>"\uE9D2","资料"=>"\uE8A5","草稿"=>"\uE70F",_=>"\uE8BD"};
        Studio.Label(canvas,icon,new(10+shift,top,size,Row),16*scale,iconInk,FontStyle.Regular,TextFormatFlags.HorizontalCenter,"Segoe MDL2 Assets");
        int left=size+24+shift;
        Studio.Label(canvas,entry.Title,new(left,top,Width*64/100-left,Row),15*scale,ink);
        Studio.Label(canvas,entry.Type,new(Width*66/100,top,Width/9,Row),14*scale,iconInk);
        Studio.Label(canvas,entry.When(),new(0,top,Width-44,Row),14*scale,Studio.Quiet,FontStyle.Regular,TextFormatFlags.Right);
        Studio.Label(canvas,"\uE76C",new(Width-34+shift/2,top,26,Row),12*scale,iconInk,FontStyle.Regular,TextFormatFlags.Left,"Segoe MDL2 Assets");
        canvas.DrawLine(line,8,top+Row-1,Width-8,top+Row-1);
    }
}

/// <summary>Brushed metal: projected circular layers, anisotropic highlights and an emissive seam. O(layers).</summary>
internal sealed class LandingHero:Panel
{
    internal event Action? Resume,Review,Talk;
    internal bool Active,Busy,Listening;
    internal readonly FramePulse Pulse;
    private float speedX,speedY;
    private float energy=.18f,tiltX,tiltY,targetX,targetY;
    internal float Energy=>energy;
    private readonly Button resume=new StudioButton{Text="▶    查看实验",BackColor=Color.Ivory,Cursor=Cursors.Hand,Name="resume"};
    private readonly Button review=new StudioButton{Text="历史报告",BackColor=Studio.Rail,Cursor=Cursors.Hand,Name="review"};
    private string heading="打开研究室",description="查看本地实验和历史报告";
    private int hover;
    private float phase;
    internal LandingHero()
    {
        DoubleBuffered=ResizeRedraw=true;BackColor=Studio.Black;
        Controls.AddRange([resume,review]);resume.Click+=(_,_)=>Resume?.Invoke();review.Click+=(_,_)=>Review?.Invoke();
        Pulse=new(this,Advance);
        MouseMove+=(_,e)=>PointAt(e.Location);
        MouseLeave+=(_,_)=>PointAt(null);
        VisibleChanged+=(_,_)=>{if(!Visible)PointAt(null);};
        MouseClick+=(_,e)=>{if(e.X>Width*.46)Talk?.Invoke();};
    }

    internal void PointAt(Point? point)
    {
        hover=point is {} location && location.X>Width*.46?1:0;
        Cursor=hover>0?Cursors.Hand:Cursors.Default;
        targetX=hover==0?0:Math.Clamp((point!.Value.X/(float)Math.Max(1,Width)-.72f)*4,-1,1);
        targetY=hover==0?0:Math.Clamp((point!.Value.Y/(float)Math.Max(1,Height)-.5f)*2,-1,1);
    }

    // Exact damped oscillator step keeps the return smooth across long or short frames.
    private static void Follow(ref float position,ref float speed,float goal,float seconds)
    {
        const float damping=11,frequency=9;
        float distance=position-goal,decay=MathF.Exp(-damping*seconds);
        var (sine,cosine)=MathF.SinCos(frequency*seconds);
        float slope=(speed+damping*distance)/frequency;
        float next=decay*(distance*cosine+slope*sine);
        speed=decay*frequency*(slope*cosine-distance*sine)-damping*next;
        position=goal+next;
    }

    private void Advance(float seconds)
    {
        float blend=1-MathF.Exp(-seconds*7.6f);
        energy+=((Busy||Listening?1:Active||hover>0?.8f:.18f)-energy)*blend;
        Follow(ref tiltX,ref speedX,targetX,seconds);
        Follow(ref tiltY,ref speedY,targetY,seconds);
        phase=(phase+seconds*1.08f)%(MathF.Tau*50);
        Invalidate(new Rectangle(Width*42/100,0,Width*58/100,Height));
    }
    internal void SetRun(string count,bool complete)
    {
        heading=count.Length==0?"打开研究室":complete?"多轮记忆验证":"继续上次的研究";
        description=count.Length==0?"查看本地实验和历史报告":(complete?"实验已完成":"实验记录")+"   ·   "+count+" 轮对话";
        resume.Text=count.Length==0?"打开研究室":"▶    回放实验";Invalidate();
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);if(Width<300)return;
        int w=Math.Min(Width/6,168*DeviceDpi/96),h=Math.Clamp(Height/7,33,52);
        resume.SetBounds(Width/30,Height*69/100,w,h);
        review.SetBounds(resume.Right+15,resume.Top,w*4/5,h);
    }
    protected override void OnPaint(PaintEventArgs args)
    {
        var g=args.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(Width<300||Height<100)return;
        if(args.ClipRectangle.Left<Width*.42)DrawHeading(g);
        DrawDiscs(g);
        Pulse.Painted();
    }

    private void DrawHeading(Graphics g)
    {
        int x=Width/30,w=Width*43/100;
        float s=Math.Clamp(Math.Min(Height/320f,Width/1080f),.73f,1.5f);
        using var bar=new Pen(Studio.Orange,2.6f*s);
        for(int i=0;i<5;i++){
            float h=s*(i==2?11:i%2==0?4:8);
            g.DrawLine(bar,x+3+i*5*s,Height*.228f-h,x+3+i*5*s,Height*.228f+h);
        }
        Studio.Label(g,Listening?"麦克风开启     ·    本地模式":"语音待机     ·    本地模式",new(x+(int)(38*s),Height*15/100,w,Height*16/100),16*s,Studio.Text);
        Studio.Label(g,heading,new(x,Height*29/100,w,Height*23/100),39*s,Studio.Text,FontStyle.Bold);
        Studio.Label(g,description,new(x,Height*51/100,w,Height*12/100),16*s,Studio.Quiet);
    }

    private void DrawDiscs(Graphics g)
    {
        var saved=g.Save();
        float scale=Math.Min(Width*.56f/600,Height*.97f/300);
        float focus=energy;
        g.TranslateTransform(Width*.722f,Height*.54f);
        g.ScaleTransform(scale,scale);
        Glow(g,52,119,167,19,Color.FromArgb(121,250,92,35));
        g.TranslateTransform(tiltX*9,-5+MathF.Sin(phase)*5+tiltY*6-energy*6);
        g.RotateTransform(-17+1.4f*MathF.Cos(.68f*phase)+3*tiltX+2*tiltY);
        float pitch=5.6f+focus*(2.1f+.65f*MathF.Sin(phase*2));
        DrawShell(g,pitch);
        Polish(g,pitch);
        float x=25+MathF.Sin(phase)*65+55*tiltX;
        float y=78*MathF.Sqrt(1-x*x/77000f)-6;
        Glow(g,x,y,156,11,Color.FromArgb(176,255,83,14));
        Glow(g,x,y,90,3.2f,Color.FromArgb(255,255,176,58));
        Glow(g,x,y,57,1.6f,Color.FromArgb(255,255,252,217));
        g.Restore(saved);
    }

    private static RectangleF LayerBounds(int depth,float pitch)
    {
        float radius=271-.43f*(depth-6)*(depth-6),height=78-depth*.7f;
        return new(-radius,(depth-8)*pitch-height,radius*2,height*2);
    }

    private void DrawShell(Graphics canvas,float pitch)
    {
        using var body=new GraphicsPath();
        body.AddArc(LayerBounds(0,pitch),180,180);
        for(int i=1;i<17;i++)body.AddLine(LayerBounds(i-1,pitch).Right,(i-9)*pitch,LayerBounds(i,pitch).Right,(i-8)*pitch);
        body.AddArc(LayerBounds(17,pitch),0,180);
        for(int i=16;i>=0;i--)body.AddLine(LayerBounds(i+1,pitch).Left,(i-7)*pitch,LayerBounds(i,pitch).Left,(i-8)*pitch);
        body.CloseFigure();
        using var surface=new LinearGradientBrush(new RectangleF(-273,-150,546,300),Color.Black,Color.Black,0f);
        surface.InterpolationColors=new ColorBlend{
            Colors=[Color.FromArgb(165,155,149),Color.FromArgb(39,38,44),Color.FromArgb(11,11,15),
                Color.FromArgb(76,42,30),Color.FromArgb(11,11,14),Color.FromArgb(122,110,98)],
            Positions=[0,.065f,.29f,.61f+tiltX*.08f,.87f,1]};
        canvas.FillPath(surface,body);
        using var rim=new Pen(Color.FromArgb(124,138,133,139),.9f);
        using var copper=new Pen(Color.FromArgb(180,203,116,70),.85f);
        using var seam=new Pen(Color.OrangeRed,1.7f+energy);
        for(int i=17;i>=0;i--)
            canvas.DrawArc(i==7?seam:i>13?copper:rim,LayerBounds(i,pitch),0,180);
    }

    private void Polish(Graphics g,float pitch)
    {
        float center=-8*pitch;
        var rect=new RectangleF(-256,center-78,512,156);
        using var light=new LinearGradientBrush(rect,Color.Black,Color.Black,0f);
        light.InterpolationColors=new ColorBlend{
            Colors=[Color.FromArgb(107,104,105),Color.FromArgb(24,24,28),Color.FromArgb(42,42,44),
                Color.FromArgb(195,190,186),Color.FromArgb(65,62,65),Color.FromArgb(18,18,22)],
            Positions=[0,.12f,.32f,.57f+.13f*tiltX+.055f*MathF.Sin(phase),.83f,1]};
        g.FillEllipse(light,rect);
        using var groove=new Pen(Color.FromArgb(64,4,4,8),.82f);
        using var ring=new Pen(Color.FromArgb(49,255,249,237),.54f);
        for(int i=0;i<33;i++){
            float radius=255-i*6.4f,h=radius*.304f;
            g.DrawEllipse(groove,-radius,center-h,2*radius,2*h);
            if(i%3==0)g.DrawEllipse(ring,-radius,center-h+.62f,2*radius,2*h);
        }
        DrawCore(g,center);
    }

    private void DrawCore(Graphics canvas,float center)
    {
        using var core=new SolidBrush(Color.FromArgb(17,16,20));
        using var rim=new Pen(Color.FromArgb(189,181,174),1.2f);
        using var halo=new Pen(Color.FromArgb(255,107,55),2.3f);
        canvas.FillEllipse(core,-45,center-14,90,28);
        canvas.DrawEllipse(rim,-45,center-14,90,28);
        float angle=phase*180/MathF.PI+tiltX*67;
        canvas.DrawArc(halo,-45,center-14,90,28,angle,36+energy*80);
        for(int i=0;i<3;i++)
            canvas.DrawLine(halo,-17+i*10,center+4,-7+i*10,center-4);
        using var trace=new Pen(Color.FromArgb((int)(55+175*energy),255,165,98),1.5f);
        for(int i=0;i<3;i++){
            float radius=85+54*i+15*MathF.Sin(phase*1.3f+i);
            float depth=radius*.304f;
            canvas.DrawArc(trace,-radius,center-depth,2*radius,2*depth,angle+120*i,17+energy*25);
        }
    }

    private static void Glow(Graphics g,float x,float y,float rx,float ry,Color color)
    {
        using var path=new GraphicsPath();path.AddEllipse(x-rx,y-ry,2*rx,2*ry);
        using var light=new PathGradientBrush(path){CenterColor=color,SurroundColors=[Color.FromArgb(0,color)]};
        g.FillPath(light,path);
    }

}
