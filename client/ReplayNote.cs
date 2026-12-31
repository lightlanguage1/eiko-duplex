using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

/// <summary>Paint an empty editor cue without ever including it in the submitted text.</summary>
internal sealed class PromptEditor:TextBox
{
    internal string Hint="";
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if(m.Msg is not (15 or 792)||TextLength!=0||Width<60)return;
        using var g=m.Msg==792&&m.WParam!=0?Graphics.FromHdc(m.WParam):Graphics.FromHwnd(Handle);
        using var stroke=new Pen(Studio.Orange,2);
        g.DrawLine(stroke,2,1,2,Font.Height);
        Studio.Label(g,Hint,new(12,0,Width-16,Font.Height+2),Font.SizeInPoints*g.DpiY/72,Studio.Quiet);
    }
}

/// <summary>Experiment text is read-only and never appended to the user's thread.</summary>
internal sealed class ReplayNote:Panel
{
    private readonly RichTextBox response=new(){ReadOnly=true,BorderStyle=BorderStyle.None,DetectUrls=false,
        Font=new(Studio.Face,11),BackColor=Studio.Black,ForeColor=Studio.Text,ScrollBars=RichTextBoxScrollBars.Vertical,
        AccessibleName="历史实验回答"};
    private NativeExperimentPreview? source;
    private int shown;
    internal ReplayNote()
    {
        DoubleBuffered=ResizeRedraw=true;BackColor=Studio.Black;Controls.Add(response);
        Resize+=(_,_)=>LayoutText();
    }
    internal void SetSample(NativeExperimentPreview view)
    {
        source=view;
        if(!view.Ready)return;
        if(shown!=view.SelectedTurn){
            shown=view.SelectedTurn;
            int boundary=view.Answer.LastIndexOf("</think>",StringComparison.OrdinalIgnoreCase);
            response.Text=(boundary<0?view.Answer:view.Answer[(boundary+8)..]).Trim();
            response.Select(0,0);response.ScrollToCaret();
        }
        Invalidate();
    }
    private void LayoutText()
    {
        int top=Height*33/100;
        response.SetBounds(0,top,Width,Math.Max(34,Height*30/100));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        if(source is not {Ready:true} sample){
            Studio.Label(g,"读取实验记录中…",ClientRectangle,14,Studio.Quiet);return;
        }
        float scale=DeviceDpi/96f;
        int left=Width/8,h=Height*21/100;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var shade=new SolidBrush(Color.FromArgb(40,40,43));
        using var shape=StudioFrame.Shape(Width-left,h,16);
        var state=g.Save();g.TranslateTransform(left,0);g.FillPath(shade,shape);g.Restore(state);
        TextRenderer.DrawText(g,sample.Question,response.Font,new Rectangle(left+14,7,Width-left-30,Math.Max(1,h-16)),
            Studio.Text,TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
        int y=h+3;
        Studio.Wing(g,1,y+Height*.048f,31*scale,Studio.Orange);
        Studio.Label(g,$"E I K O    /    实验原答   ·   第 {shown} 轮",new((int)(40*scale),y,Width-54,Height/9),14*scale,Studio.Quiet,FontStyle.Bold);
        DrawMetrics(g,sample,scale);
    }
    private void DrawMetrics(Graphics g,NativeExperimentPreview row,float scale)
    {
        int h=Height*8/100,top=Height-h*4;
        using var line=new Pen(Studio.Line);
        string[] names=["读取响应 F","最小值","选中层","最大值"];
        string[] layers=["层号","—",row.SelectedLayer.ToString(),"—"];
        string[] values=["范数",row.Minimum.ToString("F4"),row.Value.ToString("F4"),row.Maximum.ToString("F4")];
        for(int i=0;i<4;i++){
            int y=top+i*h;
            Color ink=i==2?Studio.Orange:i==0?Studio.Quiet:Studio.Text;
            Studio.Label(g,names[i],new(4,y,Width/3,h),14*scale,ink);
            Studio.Label(g,layers[i],new(Width*46/100,y,Width/4,h),14*scale,ink);
            Studio.Label(g,values[i],new(Width*72/100,y,Width/4,h),14*scale,ink);
            g.DrawLine(line,0,y+h-1,Width,y+h-1);
        }
    }
}
