using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

/// <summary>Interactive local charts. Rust samples two series in O(N).</summary>
internal sealed class NativeMath : UserControl
{
    private const int Samples=321;
    private static readonly Color Ink=Color.FromArgb(244,241,235), Accent=Color.FromArgb(255,97,61), Jade=Color.FromArgb(114,224,213);
    private static readonly string[] Titles=["KV 缓存","FFN 与专家","扩散与流匹配","Softmax 温度"];
    private static readonly string[] Fields=["并发数 词元数 缓存层数 KV头数 头宽 位数","残差宽度 中间宽度 专家总数 每词活跃","噪声Z 数据X 生成进度","分数A 分数B 温度"];
    private static readonly decimal[][] Presets=[[1,32768,15,8,128,8],[3072,12288,8,2],[-1,2,0.5m],[2,0,1]];
    private static readonly string[] Legend=["当前精度    /    16 位基准","全部参数    /    每词激活","线性插值    /    三角插值","类别 A    /    类别 B"];
    private static readonly string[] Notes=[
        "横轴为词元数。仅计算 K、V 的数据占用，不包括量化元数据、分页和模型权重。",
        "横轴为中间宽度。单层门控 FFN 有三张主矩阵，不含共享专家和路由。",
        "横轴为生成进度。线性路径 (1−t) Z + t X，三角路径 cos(πt/2) Z + sin(πt/2) X。",
        "横轴为温度 0.05 至 5。温度升高时，两个类别的概率趋向均匀。"];
    private readonly FlowLayoutPanel tabs=new(){Dock=DockStyle.Top,Height=61};
    private readonly FlowLayoutPanel inputs=new(){Dock=DockStyle.Top,Height=90};
    private readonly Label summary=new(){Dock=DockStyle.Top,Height=66,ForeColor=Accent,Font=new Font("Microsoft YaHei UI",13,FontStyle.Bold)};
    private readonly Label note=new(){Dock=DockStyle.Bottom,Height=58};
    private readonly double[] series=new double[Samples*2+2];
    private readonly List<NumericUpDown> fields=new();
    private readonly PlotPanel plot=new(){Dock=DockStyle.Fill};
    private int mode;
    private double marker;
    private int cursorSample=-1;
    private sealed class PlotPanel:Panel {internal PlotPanel(){DoubleBuffered=true;ResizeRedraw=true;}}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Curve(int kind,double[] parameters,[Out] double[] output,nuint size);
    private static readonly Lazy<Curve> Kernel=new(LoadKernel);
    private static Curve LoadKernel()
    {
        var path=Path.Combine(WorkspacePaths.MapRoot,"offline","curve_engine.dll");
        if(!File.Exists(path))return SamplePortable;
        var handle=System.Runtime.InteropServices.NativeLibrary.Load(path);
        var entry=System.Runtime.InteropServices.NativeLibrary.GetExport(handle,"eiko_curve_v1");
        return Marshal.GetDelegateForFunctionPointer<Curve>(entry);
    }

    /// <summary>Equivalent curves for standalone installations without the optional Rust library. O(samples).</summary>
    private static int SamplePortable(int kind,double[] values,double[] output,nuint size)
    {
        int count=checked((int)size);
        for(int i=0;i<count;i++){
            double fraction=i/(double)(count-1);
            (output[i],output[i+count])=EvaluatePair(kind,values,fraction);
        }
        (output[^2],output[^1])=EvaluatePair(kind,values,kind>=2?values[2]:1);
        return 0;
    }

    private static (double,double) EvaluatePair(int kind,double[] values,double fraction)
    {
        double units=values[0]*values[1]*fraction;
        if(kind==0){
            double gib=2*units*values[2]*values[3]*values[4]/(8d*1024*1024*1024);
            return (gib*values[5],gib*16);
        }
        if(kind==1)return (3*units*values[2]/1e6,3*units*values[3]/1e6);
        if(kind==2){
            var (sine,cosine)=Math.SinCos(fraction*Math.PI/2);
            return ((1-fraction)*values[0]+fraction*values[1],cosine*values[0]+sine*values[1]);
        }
        double probability=1/(1+Math.Exp((values[1]-values[0])/(.05+4.95*fraction)));
        return (probability,1-probability);
    }

    internal NativeMath()
    {
        BackColor=Color.FromArgb(16,17,19); ForeColor=Ink; Padding=new Padding(32);
        Font=new Font("Microsoft YaHei UI",10f);
        Controls.AddRange([plot,note,summary,inputs,tabs]);
        foreach(string name in Titles.Append("复位"))
        {
            var button=new StudioButton{Text=name,FlatStyle=FlatStyle.Flat,Width=126,Height=38,Cursor=Cursors.Hand};
            button.FlatAppearance.BorderSize=0;
            button.Click+=(_,_)=>Choose(name=="复位"?mode:Array.IndexOf(Titles,name));
            tabs.Controls.Add(button);
        }
        plot.Paint+=(_,e)=>DrawPlot(e.Graphics);
        plot.MouseDown+=(_,e)=>Scrub(e);
        plot.MouseMove+=(_,e)=>{
            if(e.Button==MouseButtons.Left)Scrub(e);
            int index=(int)Math.Round((Samples-1)*(e.X-72d)/Math.Max(1,plot.Width-102));
            cursorSample=index>=0&&index<Samples?index:-1;
            plot.Invalidate();
        };
        plot.MouseLeave+=(_,_)=>{cursorSample=-1;plot.Invalidate();};
        Resize+=(_,_)=>FitStrip();
        Choose(0);
    }

    private void FitStrip()
    {
        Padding=new Padding(Width<800?14:28);
        int tabWidth=Math.Clamp(tabs.Width/5-8,72,128);
        foreach(Control tab in tabs.Controls)tab.Width=tabWidth;
        int fieldWidth=Math.Clamp(inputs.Width/Math.Max(1,inputs.Controls.Count)-8,61,134);
        foreach(Control entry in inputs.Controls)entry.Width=fieldWidth;
    }

    private void Scrub(MouseEventArgs args)
    {
        if(mode<2)return;
        var fraction=Math.Clamp((args.X-72d)/Math.Max(1,plot.Width-102),0,1);
        fields[2].Value=(decimal)Math.Round(mode==2?fraction:0.05+4.95*fraction,3);
    }

    internal void Choose(int index)
    {
        mode=index;
        cursorSample=-1;
        plot.Cursor=mode<2?Cursors.Cross:Cursors.SizeWE;
        for(int i=0;i<tabs.Controls.Count;i++){
            tabs.Controls[i].BackColor=i==index?Accent:Color.FromArgb(27,28,32);
            tabs.Controls[i].ForeColor=i==index?Color.White:Ink;
        }
        while(inputs.Controls.Count>0)inputs.Controls[0].Dispose();
        fields.Clear();
        foreach(string name in Fields[mode].Split(' '))AddInput(name,fields.Count);
        note.Text=Notes[index]+(index>=2?"   拖动图表调整取样位置。":"");
        FitStrip();Calculate();
    }

    private void AddInput(string name,int index)
    {
        bool fractional=mode>=2,progress=fractional && index==2;
        var box=new Panel{Width=114,Height=73};
        var field=new NumericUpDown{BackColor=Color.FromArgb(27,28,32),ForeColor=Ink,BorderStyle=BorderStyle.FixedSingle,Dock=DockStyle.Top,Minimum=progress?(mode==2?0:0.05m):fractional?-100:1,
            Maximum=progress?(mode==2?1:5):fractional?100:100000000,
            DecimalPlaces=fractional?3:0,Increment=fractional?0.05m:1,Value=Presets[mode][index]};
        foreach(Control part in field.Controls){
            if(part is TextBox)continue;
            part.Paint+=(_,paint)=>PaintArrows(paint.Graphics,part.ClientRectangle);
        }
        field.ValueChanged+=(_,_)=>Calculate();
        box.Controls.Add(field);
        box.Controls.Add(new Label{Text=name,Dock=DockStyle.Top,Height=28});
        fields.Add(field);inputs.Controls.Add(box);
    }

    private static void PaintArrows(Graphics canvas,Rectangle rect)
    {
        canvas.Clear(Color.FromArgb(45,46,51));
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        using var stroke=new Pen(Ink,1.4f);
        int x=rect.Width/2,top=rect.Height/4,bottom=rect.Height*3/4;
        canvas.DrawLines(stroke,new Point[]{new(x-3,top+1),new(x,top-2),new(x+3,top+1)});
        canvas.DrawLines(stroke,new Point[]{new(x-3,bottom-1),new(x,bottom+2),new(x+3,bottom-1)});
    }

    internal string Metric=>summary.Text;
    private void Calculate()
    {
        var values=new double[6];
        for(int i=0;i<fields.Count;i++)values[i]=(double)fields[i].Value;
        plot.Visible=mode!=1||values[3]<=values[2];
        if(mode==1 && values[3]>values[2]){summary.Text="每词活跃数不能超过专家总数";return;}
        if(mode==3)values[2]=(values[2]-0.05)/4.95;
        if(Kernel.Value(mode,values,series,Samples)!=0)throw new ArithmeticException("无法计算曲线");
        marker=mode>=2?values[2]:1;
        double first=series[^2],second=series[^1];
        summary.Text=mode switch {
            0=>$"{first:F4} GiB     ·     FP16  {second:F4} GiB     ·     每序列每词元  {first*1048576/values[0]/values[1]:F2} KiB",
            1=>$"门控  {first:F2} M     ·     激活  {second:F2} M     ·     普通  {first*2/3:F2} M",
            2=>$"线性  {first:F3}     ·     三角  {second:F3}     ·     线性速度  {values[1]-values[0]:F3}     ·     三角速度  {Math.PI/2*(values[1]*Math.Cos(marker*Math.PI/2)-values[0]*Math.Sin(marker*Math.PI/2)):F3}",
            _=>$"类别 A    {first:P2}        类别 B    {second:P2}"};
        plot.Invalidate();
    }

    private void DrawPlot(Graphics canvas)
    {
        if(plot.Width<150||plot.Height<130)return;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        float width=plot.Width-102,height=plot.Height-99;
        double min=Math.Min(0,series.Min()),span=Math.Max(0.001,series.Max()-min);
        using var line=new Pen(Color.FromArgb(51,51,55));
        for(int i=0;i<=4;i++){
            float y=45+height*i/4;
            canvas.DrawLine(line,72,y,72+width,y);
            canvas.DrawString((min+span*(4-i)/4).ToString("G4"),Font,Brushes.Silver,1,y-10);
            double end=mode<2?(double)fields[1].Value:mode==2?1:5;
            canvas.DrawString((mode==3?0.05+4.95*i/4:end*i/4).ToString("0.##"),Font,Brushes.Silver,59+width*i/4,y:55+height);
        }
        float cursor=72+(float)marker*width;
        canvas.DrawLine(Pens.SlateGray,cursor,45,cursor,45+height);
        for(int i=1;i>=0;i--)DrawSeries(canvas,i,j=>new PointF(72+width*j/(Samples-1),
            45+height*(float)(1-(series[i*Samples+j]-min)/span)));
        if(cursorSample>=0)DrawSample(canvas,width,height);
    }

    private void DrawSample(Graphics canvas,float width,float height)
    {
        double ratio=cursorSample/(double)(Samples-1);
        float x=72+(float)ratio*width;
        double value=mode switch{0 or 1=>(double)fields[1].Value*ratio,2=>ratio,_=>.05+4.95*ratio};
        string description=$"{value:G5}   /   {series[cursorSample]:G5}   ·   {series[cursorSample+Samples]:G5}";
        using var cursorPen=new Pen(Ink,1){DashStyle=DashStyle.Dot};
        canvas.DrawLine(cursorPen,x,45,x,45+height);
        var size=TextRenderer.MeasureText(description,Font);
        int left=Math.Max(0,Math.Min((int)x+6,plot.Width-size.Width-15));
        var area=new Rectangle(left,47,size.Width+12,size.Height+8);
        using var fill=new SolidBrush(Color.FromArgb(51,51,55));
        canvas.FillRectangle(fill,area);
        TextRenderer.DrawText(canvas,description,Font,area,Color.White,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
    }

    private void DrawSeries(Graphics canvas,int index,Func<int,PointF> convert)
    {
        using var stroke=new Pen(index==0?Accent:Jade,3f);
        if(index==1)stroke.DashStyle=DashStyle.Dash;
        using var brush=new SolidBrush(stroke.Color);
        canvas.DrawString("●   "+Legend[mode].Split('/')[index].Trim(),Font,brush,72+index*170,1);
        canvas.DrawLines(stroke,Enumerable.Range(0,Samples).Select(convert).ToArray());
        var point=convert((int)Math.Round(marker*(Samples-1)));
        canvas.FillEllipse(brush,point.X-5,point.Y-5,10,10);
    }
}
