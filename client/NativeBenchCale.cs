using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>Offline Cale workbench. The two editable drafts survive switching pages.</summary>
internal sealed partial class NativeBench
{
    private RichTextBox caleEditor=null!,caleReport=null!;
    private StudioPicker caleSource=null!;
    private readonly Dictionary<string,string> caleDrafts=[];
    private string caleKey=CaleAudit.Specialist;

    private Panel BuildCale()
    {
        caleEditor=Reader();caleEditor.ReadOnly=false;caleEditor.BackColor=Mist;
        caleEditor.AccessibleName="Cale 任务 JSON";caleEditor.Font=new Font("Consolas",11);
        caleEditor.Text=CaleAudit.Sources[caleKey];
        caleReport=Reader();caleReport.AccessibleName="审查结果与原文";
        var tools=Strip();
        tools.Controls.AddRange([ActionButton("专用模型",()=>OpenRecipe(CaleAudit.Specialist)),
            ActionButton("分类器",()=>OpenRecipe(CaleAudit.Micro)),ActionButton("导入",ImportCale),
            ActionButton("导出",ExportCale),ActionButton("审查样本",AuditCale,true)]);
        var columns=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        columns.ColumnStyles.Add(new(SizeType.Percent,54));columns.ColumnStyles.Add(new(SizeType.Percent,46));
        columns.RowStyles.Add(new(SizeType.Percent,100));
        var left=Section(caleEditor,"Cale    /    任务配方",tools);
        var right=Section(caleReport,"审查与资料",BuildCalePicker());
        right.Padding=new Padding(18,0,0,0);
        columns.Controls.Add(left,0,0);columns.Controls.Add(right,1,0);
        var page=new Panel{Dock=DockStyle.Fill};page.Controls.Add(columns);
        StudioScroll.Attach(caleReport);
        caleEditor.TextChanged+=(_,_)=>{raw.Remove(6);caleReport.Clear();SetNote("配方已编辑，请重新审查。切换页面保留草稿，退出前请导出。");};
        return page;
    }

    private Control BuildCalePicker()
    {
        caleSource=new StudioPicker{Dock=DockStyle.Fill,AccessibleName="Cale 离线资料",DropDownWidth=610};
        caleSource.Items.Add("样本审查   /   当前配方");
        foreach(var key in CaleAudit.Sources.Keys)
            caleSource.Items.Add(key.Replace("labs/decomposition/hyperlab/smorgasbord/","代码 / ").Replace("prototypes/","原型 / "));
        caleSource.SelectedIndex=0;
        caleSource.SelectedIndexChanged+=(_,_)=>{
            if(caleSource.SelectedIndex==0){AuditCale();return;}
            string key=CaleAudit.Sources.Keys.ElementAt(caleSource.SelectedIndex-1);
            caleReport.Text=CaleAudit.Sources[key];
            TopOf(caleReport);SetNote("ParkingSoman / Cale_Experimentation   ·   a2c0a5f   ·   "+key);
        };
        var row=new Panel{Dock=DockStyle.Top,Height=47,Padding=new Padding(0,4,0,5)};
        row.Controls.Add(caleSource);
        return row;
    }

    private void OpenRecipe(string key)
    {
        caleDrafts[caleKey]=caleEditor.Text;
        caleKey=key;
        caleEditor.Text=caleDrafts.TryGetValue(key,out var recipe)?recipe:CaleAudit.Sources[key];
        TopOf(caleEditor);AuditCale();
    }

    private void ImportCale()
    {
        using var dialog=new OpenFileDialog{Filter="Cale 配方 (*.json)|*.json"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try{
            var file=new FileInfo(dialog.FileName);
            if(file.Length>1024*1024)throw new InvalidDataException("配方超过 1 MiB，请选择小型任务 JSON");
            string content=File.ReadAllText(file.FullName);
            string key=file.FullName;
            caleDrafts[caleKey]=caleEditor.Text;
            if(caleDrafts.TryGetValue(key,out var previous)&&previous!=content){
                if(MessageBox.Show(this,"重新导入将替换这个文件的编辑草稿，继续吗？","Cale",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            }
            caleKey=key;
            caleEditor.Text=content;TopOf(caleEditor);AuditCale();
        }catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException){SetNote(error.Message,true);}
    }

    private void ExportCale()
    {
        AuditCale();
        if(raw.GetValueOrDefault(6) is not JsonObject report||report["ok"]!.GetValue<bool>()==false)return;
        using var dialog=new SaveFileDialog{Filter="Cale 配方 (*.json)|*.json",FileName=report["name"]+".json"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try{File.WriteAllText(dialog.FileName,caleEditor.Text);SetNote("已导出 "+dialog.FileName);}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){SetNote(error.Message,true);}
    }

    private void AuditCale()
    {
        if(caleSource.SelectedIndex!=0){caleSource.SelectedIndex=0;return;}
        caleReport.Clear();
        try{
            var result=CaleAudit.Evaluate(caleEditor.Text);
            raw[6]=result;
            var hits=result["collisions"]!.AsArray();
            Paragraph(caleReport,hits.Count==0?"未检出文本重叠":"发现重叠，请修改后再导出",
                $"{result["mode"]}    /    供体 {result["donors"]}    留出 {result["eval"]}    冲突 {hits.Count}");
            foreach(var hit in hits.Take(8))
                Paragraph(caleReport,$"留出 #{hit!["eval"]}  ↔  供体 #{hit["donor"]}",hit["match"]!.ToString());
            Paragraph(caleReport,"审查口径","英文六词片段至少含两个有效词。另查中文连续六字和相同全文。每条留出样本展示首个冲突，语义改写仍需人工复核。");
            Paragraph(caleReport,"原型索引    /    作者报告","3B、5.9B 推理核心\n6B 专用模型  ·  保留 12.5% 路由神经元\nMicro-Jev  ·  轻量单次分类\n\n在上方选择原型说明、源码或 MIT 许可证。");
            SetNote("Cale   /   本机 CPU 审查与配方导出     ·     实际裁剪需要 Apple MLX 和上游权重",hits.Count>0);
        }catch(Exception error)when(error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException){
            raw[6]=new JsonObject{["ok"]=false,["error"]=error.Message};
            Paragraph(caleReport,"配方格式有误",error.Message);SetNote("请修正任务配方",true);
        }
        TopOf(caleReport);
    }

    internal void CheckCale()
    {
        foreach(string key in new[]{CaleAudit.Specialist,CaleAudit.Micro}){
            OpenRecipe(key);
            if(raw[6]["ok"]?.GetValue<bool>()!=true)throw new IOException(raw[6].ToString());
        }
        OpenRecipe(CaleAudit.Specialist);
        string original=caleEditor.Text;
        var sample=JsonNode.Parse(original)!;
        sample["eval_prompts"]![0]!["prompt"]=sample["donor_prompts"]![0]!.DeepClone();
        caleEditor.Text=sample.ToJsonString();AuditCale();
        if(raw[6]["collisions"]?.AsArray().Count!=1)throw new IOException("Cale overlap");
        sample["donor_prompts"]![0]="识别不同项目的修改要求";
        sample["eval_prompts"]![0]!["prompt"]="请识别不同项目的修改要求。";
        caleEditor.Text=sample.ToJsonString();AuditCale();
        if(raw[6]["collisions"]?.AsArray().Count!=1)throw new IOException("Cale Chinese overlap");
        caleEditor.Text="{";AuditCale();
        if(raw[6]["ok"]!.GetValue<bool>())throw new IOException("Cale invalid JSON");
        caleEditor.Text=original;AuditCale();
    }
}
