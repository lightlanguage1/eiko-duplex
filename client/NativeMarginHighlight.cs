/// <summary>PDF excerpt selection from normalized PyMuPDF word rectangles. O(page words).</summary>
internal sealed partial class NativeLibrary
{
    private sealed record PageWord(float X,float Y,float Width,float Height,string Text)
    {
        internal RectangleF Bounds(Size area)=>new(X*area.Width,Y*area.Height,Width*area.Width,Height*area.Height);
    }
    private PageWord[] pageWords=[],markedWords=[];
    private Point? started;
    private Rectangle region;

    private void BindHighlights()
    {
        picture.Cursor=Cursors.Cross;
        margin.ClearRequested+=()=>{markedWords=[];picture.Invalidate();article.DeselectAll();};
        picture.Paint+=(_,args)=>DrawHighlights(args.Graphics);
        picture.MouseDown+=(_,args)=>{
            if(args.Button!=MouseButtons.Left)return;
            started=args.Location;region=Rectangle.Empty;
        };
        picture.MouseMove+=(_,args)=>{
            if(started==null)return;
            region=Between(started.Value,args.Location);
            picture.Invalidate();
        };
        picture.MouseUp+=(_,args)=>{
            if(started==null||args.Button!=MouseButtons.Left)return;
            region=Between(started.Value,args.Location);
            started=null;
            MarkWords();
        };
        picture.MouseLeave+=(_,_)=>{if(Control.MouseButtons==MouseButtons.None)started=null;};
    }

    private void ClearHighlights()
    {
        pageWords=[];markedWords=[];started=null;region=Rectangle.Empty;
    }

    private static Rectangle Between(Point first,Point last)=>Rectangle.FromLTRB(
        Math.Min(first.X,last.X),Math.Min(first.Y,last.Y),Math.Max(first.X,last.X),Math.Max(first.Y,last.Y));

    private void MarkWords()
    {
        var area=picture.ClientSize;
        markedWords=region.Width<3||region.Height<3?[]:pageWords.Where(word=>word.Bounds(area).IntersectsWith(region)).ToArray();
        margin.SelectExcerpt(string.Join(" ",markedWords.Select(word=>word.Text)));
        picture.Invalidate();
        if(markedWords.Length>0)ToggleDiscussion(true);
        else if(region.Width>=3&&region.Height>=3)caption.Text="框内没有可读取文字，请切换文字视图或直接询问整页。";
    }

    private void DrawHighlights(Graphics canvas)
    {
        using var yellow=new SolidBrush(Color.FromArgb(100,255,224,32));
        foreach(var word in markedWords)canvas.FillRectangle(yellow,word.Bounds(picture.ClientSize));
        if(started==null||region.IsEmpty)return;
        using var blue=new SolidBrush(Color.FromArgb(45,Accent));
        canvas.FillRectangle(blue,region);
        canvas.DrawRectangle(Pens.OrangeRed,region);
    }
}
