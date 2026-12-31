using System.Text.Json.Nodes;

internal sealed partial class NativeChat
{
    private string threadId=Guid.NewGuid().ToString();
    private int revision;
    private JsonArray turns=new(),images=new(),pins=new();
    private JsonObject stats=new();

    private void Schedule()
    {
        if(restoring)return;
        dirty=true;autosave.Stop();autosave.Start();
    }

    private async Task AutoSave()
    {
        autosave.Stop();
        if(working)return;
        backgroundSave=true;
        try{await Run(SaveDraft);}
        finally{backgroundSave=false;}
    }

    private async Task SaveDraft()
    {
        if(!dirty)return;
        autosave.Stop();
        var original=draft.Text;
        var result=await Request("threads/save",new{id=threadId,revision,model=Number,turns,draft=original,draft_images=images,stats});
        revision=result["revision"]!.GetValue<int>();
        dirty=original!=draft.Text;
    }

    private void Restore(JsonObject row)
    {
        restoring=true;
        threadId=row["id"]?.ToString()??Guid.NewGuid().ToString();
        revision=row["revision"]?.GetValue<int>()??0;
        turns=row["turns"]?.AsArray()??new();stats=row["stats"]?.AsObject()??new();
        images=row["draft_images"]?.AsArray()??new();
        draft.Text=row["draft"]?.ToString()??"";
        pins.Clear();reference.Text="引用资料";
        if(snapshot!["active"]==null&&row["model"]!=null)SetModel(row["model"]!.GetValue<int>());
        title=summary=row["title"]?.ToString()??"";
        dirty=false;restoring=false;
        RenderHistory();_ = RenderImages();PresentationChanged?.Invoke();
    }

    internal void PinDocument(int number,int page)
    {
        if(!pins.Any(pin=>pin!["number"]!.GetValue<int>()==number&&pin["page"]!.GetValue<int>()==page)){
            if(pins.Count==5){MessageBox.Show(this,"最多引用五页，请先移除其他资料。");return;}
            pins.Add(new JsonObject{["number"]=number,["page"]=page});
        }
        if(library.SelectedIndex==3)library.SelectedIndex=0;
        reference.Text=$"资料 · {pins.Count}";
        draft.Focus();
    }

    private void BrowseReference()
    {
        if(pins.Count==0){browse();return;}
        var menu=new ContextMenuStrip{BackColor=Fog,ForeColor=Ink,Renderer=new ToolStripProfessionalRenderer(new NightColors())};
        menu.Items.Add("继续选择",null,(_,_)=>browse());
        foreach(var pin in pins.OfType<JsonNode>())
            menu.Items.Add($"移除 #{pin["number"]} / {pin["page"]}",null,(_,_)=>{
                pins.Remove(pin);reference.Text=pins.Count==0?"引用资料":$"资料 · {pins.Count}";});
        menu.Closed+=(_,_)=>BeginInvoke(menu.Dispose);menu.Show(reference,0,reference.Height);
    }

    private readonly List<(int Start,int End,string Route)> citations=[];
    private bool linkedCitations;

    private void RenderHistory()
    {
        photoLog.Visible=turns.Any(row=>row?["images"] is JsonArray {Count:>0});
        Arrange();
        citations.Clear();
        transcript.Clear();
        foreach(var row in turns.OfType<JsonNode>()){
            BeginTurn(row["role"]!.ToString()=="user");
            WriteBody(row);
            ShowSources(row["sources"] as JsonArray);
        }
        transcript.Select(transcript.TextLength,0);transcript.ScrollToCaret();
    }

    // RichEdit PARAFORMAT2: paragraph spacing uses twips, line rule 5 uses twentieths of a line.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit,Size=188)]
    private struct ParagraphSpacing
    {
        [System.Runtime.InteropServices.FieldOffset(0)] internal int Size;
        [System.Runtime.InteropServices.FieldOffset(4)] internal int Mask;
        [System.Runtime.InteropServices.FieldOffset(156)] internal int Before;
        [System.Runtime.InteropServices.FieldOffset(160)] internal int After;
        [System.Runtime.InteropServices.FieldOffset(164)] internal int Leading;
        [System.Runtime.InteropServices.FieldOffset(170)] internal byte Rule;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern IntPtr SetParagraph(IntPtr handle,int command,IntPtr flags,ref ParagraphSpacing spacing);

    private void SpaceParagraph(int before,int after,int leading)
    {
        const int setParagraphFormat=0x447,spacingMask=0x1C0;
        var spacing=new ParagraphSpacing{
            Size=System.Runtime.InteropServices.Marshal.SizeOf<ParagraphSpacing>(),Mask=spacingMask,
            Before=before,After=after,Leading=leading,Rule=5};
        SetParagraph(transcript.Handle,setParagraphFormat,IntPtr.Zero,ref spacing);
    }

    private void BeginTurn(bool user)
    {
        transcript.Select(transcript.TextLength,0);
        bool first=transcript.TextLength==0;
        if(!first)transcript.SelectedText="\n";
        SpaceParagraph(first?0:user?320:200,80,20);
        transcript.SelectionIndent=U(6);
        transcript.SelectionColor=user?Muted:Accent;
        using var bold=new Font(Studio.Face,10,FontStyle.Bold);
        transcript.SelectionFont=bold;
        transcript.SelectedText=user?"你\n":"EIKO\n";
        SpaceParagraph(0,75,25);
        transcript.SelectionColor=user?Color.FromArgb(211,211,219):Ink;
        transcript.SelectionFont=transcript.Font;
    }

    private void WriteBody(JsonNode row)
    {
        string text=row["content"]!.ToString();
        if(text.Length>0)transcript.SelectedText=text;
        if(row["images"] is not JsonArray {Count:>0} pictures)return;
        using var caption=new Font(Studio.Face,10);
        transcript.SelectionFont=caption;
        transcript.SelectionColor=Muted;
        foreach(var picture in pictures){
            transcript.SelectedText=(text.Length>0?"\n":"")+"图片   /   "+picture!["name"];
            text=" ";
        }
    }

    private void ShowSources(JsonArray? sources)
    {
        if(sources==null||sources.Count==0)return;
        if(!linkedCitations){
            transcript.MouseMove+=(_,args)=>transcript.Cursor=CitationAt(args.Location)==null?Cursors.IBeam:Cursors.Hand;
            transcript.MouseClick+=(_,args)=>{
                if(args.Button==MouseButtons.Left&&transcript.SelectionLength==0&&CitationAt(args.Location) is string route)
                    Navigate?.Invoke(route);
            };
            linkedCitations=true;
        }
        using var caption=new Font(Studio.Face,9.5f);
        using var link=new Font(Studio.Face,9.5f,FontStyle.Underline);
        transcript.SelectedText="\n";
        SpaceParagraph(110,60,20);
        transcript.SelectionFont=caption;transcript.SelectionColor=Muted;
        transcript.SelectedText="参考资料   /   "+sources.Count;
        foreach(var source in sources.OfType<JsonNode>())WriteCitation(source,caption,link);
    }

    private void WriteCitation(JsonNode source,Font caption,Font link)
    {
        bool document=int.TryParse(source["number"]?.ToString(),out int number)&&number>0;
        if(!int.TryParse(source["page"]?.ToString(),out int page)||page<1)page=1;
        transcript.SelectedText="\n";
        SpaceParagraph(0,55,22);
        int start=transcript.TextLength;
        transcript.SelectionFont=document?link:caption;
        transcript.SelectionColor=document?Color.FromArgb(255,155,126):Muted;
        string heading=source["title"]?.ToString()??"未命名资料";
        transcript.SelectedText=document?$"#{number}   /   {page}     {heading}":"旧会话    "+heading;
        if(document)citations.Add((start,transcript.TextLength,$"doc:{number}:{page}"));
    }

    private string? CitationAt(Point point)
    {
        if(citations.Count==0)return null;
        int position=transcript.GetCharIndexFromPosition(point);
        var hit=citations.FirstOrDefault(range=>position>=range.Start&&position<range.End);
        if(hit.Route==null)return null;
        var origin=transcript.GetPositionFromCharIndex(position);
        int tolerance=U(23);
        return Math.Abs(point.X-origin.X)<=tolerance&&Math.Abs(point.Y-origin.Y)<=tolerance?hit.Route:null;
    }
}
