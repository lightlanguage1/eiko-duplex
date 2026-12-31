using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>Read the local operator manifest and run only registered examples. O(catalogue + source).</summary>
internal sealed class NativeCases:UserControl
{
    private record Example(string Topic,string Title,string Name,string Question)
    {
        public override string ToString()=>Question;
    }
    private static readonly string Folder=Path.Combine(WorkspacePaths.Project,"research_map","cases");
    private static JsonElement ReadFile(string name)=>JsonSerializer.Deserialize<JsonElement>(
        File.ReadAllText(Path.Combine(Folder,name+".json")));
    private readonly JsonElement results=ReadFile("results"),labels=ReadFile("labels");
    private readonly List<Example> examples=[];
    private readonly ComboBox sections=new StudioPicker{BackColor=Color.FromArgb(27,28,32),ForeColor=Color.FromArgb(244,241,235),DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
    private readonly TextBox filter=new(){BackColor=Color.FromArgb(45,46,51),ForeColor=Color.Gainsboro,BorderStyle=BorderStyle.FixedSingle,PlaceholderText="搜索实验名称或函数",Dock=DockStyle.Top};
    private readonly ListBox list=new(){Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,HorizontalScrollbar=false,
        IntegralHeight=false,BackColor=Color.FromArgb(27,28,32),DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=54};
    private readonly RichTextBox source=new(){Dock=DockStyle.Fill,ReadOnly=true,DetectUrls=false,BorderStyle=BorderStyle.None,
        BackColor=Color.FromArgb(27,28,32),ForeColor=Color.FromArgb(244,241,235),Font=new Font("Consolas",10)};
    private readonly Label caption=new(){Dock=DockStyle.Top,Height=76,Font=new Font("Microsoft YaHei UI",13,FontStyle.Bold)};
    private readonly RichTextBox metrics=new(){Dock=DockStyle.Top,Height=160,ReadOnly=true,DetectUrls=false,
        BorderStyle=BorderStyle.None,BackColor=Color.FromArgb(16,17,19),ForeColor=Color.FromArgb(255,97,61)};
    private readonly Button run=new StudioButton{Text="运行当前算例   /   CPU",Dock=DockStyle.Bottom,Height=42,
        ForeColor=Color.White,BackColor=Color.FromArgb(255,97,61),FlatStyle=FlatStyle.Flat};
    internal int Count=>examples.Count;
    internal NativeCases()
    {
        Font=new Font("Microsoft YaHei UI",10);
        BackColor=Color.FromArgb(16,17,19);ForeColor=Color.FromArgb(244,241,235);Padding=new Padding(20);
        var nav=new Panel{Dock=DockStyle.Left,Width=322,Padding=new Padding(0,0,20,0)};
        nav.Controls.AddRange([list,filter,sections]);
        Resize+=(_,_)=>nav.Width=Math.Clamp(Width/3,190,310);
        Controls.AddRange([source,metrics,caption,run,nav]);
        LibraryMenuRenderer.DarkScrollbars(list);
        StudioScroll.Attach(source);
        StudioScroll.Attach(metrics);
        sections.Items.Add("全部算例");
        foreach(var topic in ReadFile("index").EnumerateObject()){
            sections.Items.Add(topic.Value[0].GetString()!);
            foreach(var function in topic.Value[3].EnumerateObject())
                examples.Add(new(topic.Name,topic.Value[0].GetString()!,function.Name,function.Value[1].GetString()!));
        }
        list.DrawItem+=DrawRow;
        sections.SelectedIndexChanged+=(_,_)=>RefreshList();
        filter.TextChanged+=(_,_)=>RefreshList();
        list.SelectedIndexChanged+=(_,_)=>Display();
        run.Click+=async (_,_)=>await RunExample();
        sections.SelectedIndex=0;
    }

    private void DrawRow(object? sender,DrawItemEventArgs args)
    {
        if(args.Index<0)return;
        bool selected=(args.State&DrawItemState.Selected)!=0;
        using var fill=new SolidBrush(selected?Color.FromArgb(65,39,32):Color.FromArgb(27,28,32));
        args.Graphics.FillRectangle(fill,args.Bounds);
        TextRenderer.DrawText(args.Graphics,list.Items[args.Index].ToString(),Font,Rectangle.Inflate(args.Bounds,-7,-2),
            selected?Color.FromArgb(255,136,95):Color.FromArgb(244,241,235),TextFormatFlags.WordBreak|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
    }

    private void RefreshList()
    {
        list.BeginUpdate();list.Items.Clear();
        foreach(var entry in examples)
            if((sections.SelectedIndex==0||entry.Title==sections.Text)&&
                (entry.Question+entry.Name+entry.Title).Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase))list.Items.Add(entry);
        list.EndUpdate();
        if(list.Items.Count>0)list.SelectedIndex=0;
        else{source.Clear();metrics.Clear();caption.Text="没有匹配的算例";}
    }

    private void Display()
    {
        if(list.SelectedItem is not Example row)return;
        caption.Text=row.Title+"\n"+row.Question;
        var topic=results.GetProperty("topics").GetProperty(row.Topic);
        metrics.Text="本地验证记录   ·   "+results.GetProperty("verified_at").GetString()+"\n"+Describe(topic.GetProperty("checks").GetProperty(row.Name));
        string code=File.ReadAllText(Path.Combine(Folder,row.Topic+".py"));
        int offset=code.IndexOf("def "+row.Name+"(",StringComparison.Ordinal);
        int end=offset<0?-1:code.IndexOf("\ndef ",offset+1,StringComparison.Ordinal);
        source.Text=offset<0?code:code[offset..(end<0?code.Length:end)];
    }

    private string Describe(JsonElement result)=>string.Join("\n",result.EnumerateObject().Select(pair=>
        (labels.TryGetProperty(pair.Name,out var title)?title.GetString():pair.Name)+"   "+pair.Value));

    internal async Task RunExample()
    {
        if(list.SelectedItem is not Example row||!run.Enabled)return;
        run.Enabled=false;metrics.Text="正在运行 "+row.Name;
        try{
            var output=await Execute(row);
            if(!IsDisposed&&ReferenceEquals(list.SelectedItem,row))metrics.Text="本次 CPU 实测    ·    "+row.Name+"\n"+Describe(output);
        }
        catch(Exception error){if(!IsDisposed && ReferenceEquals(list.SelectedItem,row))metrics.Text="计算失败    "+error.Message;}
        finally{if(!IsDisposed)run.Enabled=true;}
    }
    internal bool HasResult=>metrics.Text.StartsWith("本次 CPU 实测");
    private static async Task<JsonElement> Execute(Example row)
    {
        if(!Regex.IsMatch(row.Topic,"^[a-z0-9_]+$")||!Regex.IsMatch(row.Name,"^check_[a-z0-9_]+$"))
            throw new InvalidDataException("算例名称无效");
        var options=new ProcessStartInfo(Path.Combine(WorkspacePaths.Project,@".venv\Scripts\python.exe")){
            WorkingDirectory=Folder,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        options.ArgumentList.Add("-B");options.ArgumentList.Add("-c");
        options.ArgumentList.Add("import sys,json,runpy,torch;torch.set_num_threads(1);print(json.dumps(runpy.run_path(sys.argv[1])[sys.argv[2]](),allow_nan=False))");
        options.ArgumentList.Add(row.Topic+".py");options.ArgumentList.Add(row.Name);
        using var child=Process.Start(options)??throw new IOException("无法启动算例");
        var output=child.StandardOutput.ReadToEndAsync();
        var errors=child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync();
        if(child.ExitCode!=0)throw new IOException(await errors);
        return JsonSerializer.Deserialize<JsonElement>(await output);
    }
}
