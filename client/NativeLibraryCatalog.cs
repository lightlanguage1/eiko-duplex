using System.Net.Http.Json;
using System.Text.Json.Nodes;

internal sealed partial class NativeLibrary
{
    private List<Entry> ReadTopics(Dictionary<string,int> numbers)
    {
        var output=new List<Entry>();
        foreach(var pair in topics.OrderBy(pair=>pair.Key=="README")){
            var path=Path.Combine(Root,pair.Key+".md");
            int number=numbers.GetValueOrDefault("index.html#"+pair.Key);
            if(File.Exists(path))output.Add(new Entry(pair.Value,"专题    /    "+pair.Key,File.ReadAllText(path),number,Topic:"专题"));
        }
        string research=Path.Combine(Root,"research");
        foreach(string path in Directory.EnumerateFiles(research,"*.md")){
            string body=File.ReadAllText(path);
            output.Add(new Entry(body.Split('\n')[0].TrimStart('#',' ').Trim(),"深读    /    "+Path.GetFileNameWithoutExtension(path),body,Topic:"深读"));
        }
        foreach(string source in new[]{"architecture","diffusion","training"})
            foreach(string line in File.ReadLines(Path.Combine(research,source+".jsonl")).Where(line=>!string.IsNullOrWhiteSpace(line)))
                output.Add(ResearchNote(JsonNode.Parse(line)!));
        foreach(var row in JsonNode.Parse(File.ReadAllText(Path.Combine(research,"agent_catalog.json")))!.AsArray())
            output.Add(new Entry(row![1]!.ToString(),"Agent    /    "+row[0],
               $"## 运行机制\n{row[2]}\n\n## 应用方向\n{row[3]}\n\n## 注意事项\n{row[4]}\n\n{References(row[5]!.ToString())}",Topic:"Agent 架构"));
        return output;
    }

    private static string References(string links)=>string.Join("  ·  ",links.Split(',').Select(
        reference=>int.TryParse(reference,out int number)?"#"+number:reference));

    private static Entry ResearchNote(JsonNode note)
    {
        var body=string.Join("   ",note["tags"]!.AsArray().Select(tag=>tag!.ToString()));
        body+=$"\n\n## 工作原理\n{note["mechanism"]}\n\n## 适用边界\n{note["limit"]}\n\n## 建议对照\n{note["test"]}";
        return new Entry(note["title"]!.ToString(),$"论文研读    /    {note["id"]}",body,Topic:"论文研读");
    }

    private async Task GetJournal()
    {
        var journal=(await Client.GetFromJsonAsync<JsonObject>("journal"))!;
        catalog.Clear();
        foreach(var entry in journal["entries"]!.AsArray().OrderByDescending(row=>row!["date"]!.ToString()))
        {
            string topic=topics.GetValueOrDefault(entry!["topic"]!.ToString(),"研究记录");
            var body=entry["result"]!.ToString();
            foreach(var (key,label) in new[]{("evidence","证据"),("caveat","局限"),("next","下一步")})
                if(!string.IsNullOrWhiteSpace(entry[key]?.ToString()))body+=$"\n\n## {label}\n{entry[key]}";
            catalog.Add(new Entry(entry["title"]!.ToString(),entry["date"]+"    /    "+topic,body,(int)entry["number"]!,Topic:topic));
        }
    }

    private void NewLog()
    {
        using var dialog=new Form{Text="新增研究记录",StartPosition=FormStartPosition.CenterParent,
            ClientSize=new Size(560,620),MinimumSize=new Size(480,590),Font=Font,BackColor=Paper,ForeColor=Ink};
        LibraryMenuRenderer.DarkTitle(dialog);
        var form=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=7,Padding=new Padding(20)};
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,88));form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        var topic=Selector();topic.Items.AddRange(topics.Values.ToArray());topic.SelectedItem=topics.GetValueOrDefault("local",topics.Values.First());
        form.Controls.Add(new Label{Text="专题"},0,0);form.Controls.Add(topic,1,0);
        var fields=LogFields(form);
        var save=Command("保存到本地",()=>{},true);
        save.Click+=async (_,_)=>{
            save.Enabled=false;
            try{
                var record=fields.ToDictionary(pair=>pair.Key,pair=>pair.Value.Text);
                record["topic"]=topics.Keys.ElementAt(topic.SelectedIndex);
                using var body=JsonContent.Create(record);await Submit("journal",body);
                if(!dialog.IsDisposed)dialog.DialogResult=DialogResult.OK;
            }
            catch(Exception error){MessageBox.Show(this,error.Message,"日志保存失败");save.Enabled=true;}
        };
        dialog.FormClosing+=(_,args)=>{if(!save.Enabled&&dialog.DialogResult!=DialogResult.OK)args.Cancel=true;};
        form.Controls.Add(save,1,6);dialog.Controls.Add(form);
        if(dialog.ShowDialog(this)==DialogResult.OK)RefreshJournal();
    }

    private async void RefreshJournal()=>await Guard(async ()=>{
        await GetJournal();query.Clear();scope.SelectedIndex=0;await Search();
    });

    private static Dictionary<string,TextBox> LogFields(TableLayoutPanel form)
    {
        var fields=new Dictionary<string,TextBox>();
        form.RowStyles.Add(new RowStyle(SizeType.Absolute,44));
        foreach(var (key,name,length) in new[]{("title","标题",160),("result","结果",8000),
           ("evidence","证据",1000),("caveat","局限",4000),("next","下一步",4000)})
        {
            bool multi=key!="title";
            var box=new TextBox{BackColor=Fog,ForeColor=Ink,BorderStyle=BorderStyle.FixedSingle,Dock=DockStyle.Fill,Multiline=multi,MaxLength=length,ScrollBars=ScrollBars.Vertical};
            LibraryMenuRenderer.DarkScrollbars(box);
            fields.Add(key,box);
            form.RowStyles.Add(multi?new RowStyle(SizeType.Percent,key=="result"?40:20):new RowStyle(SizeType.Absolute,42));
            form.Controls.Add(new Label{Text=name},0,fields.Count);form.Controls.Add(box,1,fields.Count);
        }
        form.RowStyles.Add(new RowStyle(SizeType.Absolute,50));
        return fields;
    }
}
