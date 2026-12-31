using System.Text.RegularExpressions;

internal sealed partial class NativeBench
{
    /// <summary>Native typesetting. Paginated at input. Layout on width changes; draw visible rows.</summary>
    private sealed class ReportArticle:ScrollCanvas
    {
        private enum Kind {Title,Heading,Subhead,Body,Code,Header,Cells,Quote}
        private sealed record Block(Kind Format,string[] Parts,int Top=0,int Height=0);
        private readonly List<Block> blocks=[];
        private readonly Font title=new("Microsoft YaHei UI",15f,FontStyle.Bold);
        private readonly Font heading=new("Microsoft YaHei UI",12f,FontStyle.Bold);
        private readonly Font subhead=new("Microsoft YaHei UI",10.5f,FontStyle.Bold);
        private readonly Font body=new("Microsoft YaHei UI",10.5f);
        private readonly Font code=new("Consolas",10.5f);
        private readonly Font table=new("Microsoft YaHei UI",9.5f);
        private const TextFormatFlags LayoutFlags=TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak|
            TextFormatFlags.NoPadding|TextFormatFlags.TextBoxControl;
        internal int Tables {get;private set;}
        internal bool TableVisible=>blocks.Any(row=>row.Format==Kind.Header&&row.Top>=offset&&row.Top<offset+Height);

        internal void NextTable()
        {
            var upcoming=blocks.FirstOrDefault(row=>row.Format==Kind.Header&&row.Top>offset+6);
            Travel(upcoming?.Top??0);
        }

        internal void ShowContent(string source,bool json)
        {
            blocks.Clear();Tables=0;
            Parse(source.Replace("\r","").Split('\n'),json);
            Measure();ToTop();
        }

        protected override void OnResize(EventArgs e){base.OnResize(e);Measure();}
        protected override void Dispose(bool disposing)
        {
            if(disposing)foreach(var style in new[]{title,heading,subhead,body,code,table})style.Dispose();
            base.Dispose(disposing);
        }

        private void Parse(string[] lines,bool json)
        {
            bool fence=false;
            for(int i=0;i<lines.Length;i++){
                string line=lines[i];
                if(!json&&line.TrimStart().StartsWith("```")){fence=!fence;continue;}
                if(fence||json||line.StartsWith("    ")){Add(Kind.Code,line.Replace("\t","    "));continue;}
                if(string.IsNullOrWhiteSpace(line))continue;
                if(i+1<lines.Length && line.Contains('|') && Separator(lines[i+1])){
                    i=ParseTable(lines,i);continue;
                }
                ParseLine(line.Trim());
            }
        }

        private static bool Separator(string text)=>text.Contains('|')&&
            text.Trim().Trim('|').Split('|').All(cell=>Regex.IsMatch(cell.Trim(),"^:?-{2,}:?$"));

        private static string Clean(string value)=>Regex.Replace(value.Replace("**","").Replace("`",""),
            @"\[([^\]]+)\]\([^\)]+\)","$1",RegexOptions.NonBacktracking);

        private void ParseLine(string line)
        {
            int level=line.Length-line.TrimStart('#').Length;
            var kind=level switch{1=>Kind.Title,2=>Kind.Heading,>2=>Kind.Subhead,_=>Kind.Body};
            if(level>0)line=line[level..].Trim();
            if(line.StartsWith("> ")){kind=Kind.Quote;line=line[2..];}
            if(line.StartsWith("- ")||line.StartsWith("* "))line="•   "+line[2..];
            Add(kind,Clean(line));
        }

        private void Add(Kind kind,string text)
        {
            const int MaxRun=640;
            while(text.Length>MaxRun){
                int end=char.IsHighSurrogate(text[MaxRun-1])?MaxRun-1:MaxRun;
                blocks.Add(new Block(kind,[text[..end]]));
                text=text[end..];
            }
            blocks.Add(new Block(kind,[text]));
        }

        private static string[] Cells(string line)=>Regex.Split(line.Trim().Trim('|'),@"(?<!\\)\|")
            .Select(part=>Clean(part.Trim().Replace(@"\|","|"))).ToArray();

        private int ParseTable(string[] lines,int first)
        {
            var header=Cells(lines[first]);
            blocks.Add(new Block(Kind.Header,header));Tables++;
            int i=first+2;
            for(;i<lines.Length&&lines[i].Contains('|');i++){
                var row=Cells(lines[i]);
                if(row.Length!=header.Length)break;
                blocks.Add(new Block(Kind.Cells,row));
            }
            return i-1;
        }

        private Font Style(Kind kind)=>kind switch{
            Kind.Title=>title,Kind.Heading=>heading,Kind.Subhead=>subhead,
            Kind.Code=>code,Kind.Header or Kind.Cells=>table,_=>body};
        private static bool IsGrid(Kind kind)=>kind is Kind.Header or Kind.Cells;
        private static int PaddingFor(Kind kind)=>kind switch{Kind.Code=>3,Kind.Header or Kind.Cells=>8,_=>0};
        private static int Gap(Kind kind)=>kind switch{
            Kind.Cells or Kind.Code=>0,Kind.Heading or Kind.Subhead=>18,Kind.Header=>10,_=>8};

        private void Measure()
        {
            if(Width<120||blocks==null)return;
            extent=0;
            for(int i=0;i<blocks.Count;i++){
                var row=blocks[i];
                int pad=PaddingFor(row.Format);
                int column=Usable/Math.Max(1,row.Parts.Length);
                var font=Style(row.Format);
                var box=new Size(Math.Max(1,column-2*pad-2),int.MaxValue);
                int max=font.Height;
                foreach(string text in row.Parts)
                    max=Math.Max(max,TextRenderer.MeasureText(text,font,box,LayoutFlags).Height);
                extent+=i==0?0:Gap(row.Format);
                int height=max+pad*2+2;
                blocks[i]=row with{Top=extent,Height=height};
                extent+=height;
            }
            extent+=20;
        }

        protected override void Render(Graphics canvas)
        {
            int first=FirstVisible();
            for(int i=first;i<blocks.Count&&blocks[i].Top<offset+Height;i++)DrawBlock(canvas,blocks[i]);
        }

        private int FirstVisible()
        {
            int low=0,high=blocks.Count;
            while(low<high){
                int test=low+(high-low)/2;
                if(blocks[test].Top+blocks[test].Height<offset)low=test+1;
                else high=test;
            }
            return low;
        }

        private void DrawBlock(Graphics canvas,Block row)
        {
            int top=row.Top-offset,pad=PaddingFor(row.Format);
            Color tone=row.Format switch{Kind.Subhead or Kind.Header=>Accent,Kind.Quote=>Gray,_=>Ink};
            using var border=new Pen(Color.FromArgb(51,51,55));
            if(row.Format==Kind.Header||row.Format==Kind.Code){
                using var fill=new SolidBrush(Mist);
                canvas.FillRectangle(fill,0,top,Usable,row.Height);
            }
            int count=row.Parts.Length;
            for(int i=0;i<count;i++){
                int x=i*Usable/count,end=(i+1)*Usable/count;
                var bounds=new Rectangle(x+pad,top+pad,Math.Max(1,end-x-2*pad),row.Height-2*pad);
                TextRenderer.DrawText(canvas,row.Parts[i],Style(row.Format),bounds,tone,LayoutFlags);
                if(IsGrid(row.Format)&&i>0)canvas.DrawLine(border,x,top,x,top+row.Height);
            }
            if(IsGrid(row.Format))canvas.DrawLine(border,0,top+row.Height-1,Usable,top+row.Height-1);
        }
    }
}
