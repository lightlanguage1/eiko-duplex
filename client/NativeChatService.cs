using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Net.Http;

internal sealed partial class NativeChat
{
    private sealed record Choice(string Caption,JsonNode Record)
    {
        public override string ToString()=>Caption;
    }
    private static readonly HttpClient Http=MakeClient();
    private JsonNode? snapshot;
    private bool syncing,working,restoring,dirty,backgroundSave;
    private CancellationTokenSource? stop;
    private string error="",engine="auto",summary="";
    private bool recall=true,guard=true;
    private readonly Dictionary<int,string> prompts=new();
    private JsonNode? Model=>(models.SelectedItem as Choice)?.Record;
    private int Number=>Model?["id"]?.GetValue<int>()??-1;
    private bool Loaded=>snapshot?["active"]?.GetValue<int>()==Number;
    private bool Loading=>snapshot?["phase"]?.ToString()=="loading";
    private static HttpClient MakeClient()
    {
        var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){
            BaseAddress=new Uri(WorkspacePaths.Library),Timeout=TimeSpan.FromSeconds(40)};
        client.DefaultRequestHeaders.Add("X-Lab","chat");
        client.DefaultRequestHeaders.Add("Origin",WorkspacePaths.Library.TrimEnd('/'));
        return client;
    }

    private static async Task Validate(HttpResponseMessage response)
    {
        if(response.IsSuccessStatusCode)return;
        string message=await response.Content.ReadAsStringAsync();
        if(message.StartsWith('{'))message=JsonNode.Parse(message)?["detail"]?.ToString()??message;
        throw new IOException($"本地服务 {(int)response.StatusCode} · "+message);
    }

    private static async Task<JsonNode> Request(string path,object? body=null)
    {
        using var response=body==null?await Http.GetAsync(path):
            await Http.PostAsync(path,body as HttpContent??JsonContent.Create(body));
        await Validate(response);
        return await response.Content.ReadFromJsonAsync<JsonNode>()??throw new IOException("未收到服务响应");
    }

    internal async Task LoadAsync()
    {
        snapshot=await Request("models");
        if(IsDisposed)return;
        var available=snapshot["models"]!.AsArray().OfType<JsonNode>().Where(m=>string.IsNullOrEmpty(m["reason"]?.ToString()));
        models.Items.Clear();
        foreach(var entry in available)
            models.Items.Add(new Choice(entry["title"]!.ToString()+(entry["vision"]!.GetValue<bool>()?" · 图文":""),entry));
        if(models.Items.Count==0)throw new IOException("未发现可用的本地模型");
        SetModel((snapshot["active"]??snapshot["loading"])?.GetValue<int>()??0);
        polling.Start();Describe();
    }

    private void SetModel(int number)
    {
        var candidate=models.Items.Cast<Choice>().FirstOrDefault(c=>c.Record["id"]!.GetValue<int>()==number);
        if(candidate!=null)models.SelectedItem=candidate;
        else if(models.SelectedIndex<0)models.SelectedIndex=0;
    }

    private async Task RefreshStatus()
    {
        syncing=true;
        try{
            snapshot=await Request("models");
            if(!IsDisposed)Describe();
        }
        catch(Exception issue){if(!IsDisposed)status.Text=issue.Message;}
        finally{syncing=false;}
    }

    private async Task Run(Func<Task> action)
    {
        if(working||!Ready)return;
        working=true;error="";Describe();
        try{await action();}
        catch(OperationCanceledException){error="操作已取消，原问题已保留";}
        catch(Exception issue){error=issue.Message;}
        finally{working=false;if(!IsDisposed){Describe();if(dirty&&error=="")Schedule();}}
    }

    private void ChooseModel()
    {
        windows.Items.Clear();if(Model==null)return;
        foreach(var amount in Model["contexts"]!.AsArray())windows.Items.Add(amount!.GetValue<int>()/1024+"K");
        int context=Loaded?snapshot!["context"]!.GetValue<int>():Model["default_context"]!.GetValue<int>();
        windows.SelectedItem=context/1024+"K";
        if(windows.SelectedIndex<0)windows.SelectedIndex=windows.Items.Count-1;
        Describe();
    }

    private int WindowSize=>Model!["contexts"]![windows.SelectedIndex]!.GetValue<int>();
    private void Describe()
    {
        if(!Ready||Model==null||windows.SelectedIndex<0)return;
        bool idle=!snapshot!["busy"]!.GetValue<bool>();
        bool reload=Loaded && snapshot["context"]!.GetValue<int>()!=WindowSize;
        string phase=Loading?"加载中":!idle?"运行中":Loaded?"已就绪":"未加载";
        load.Text=Loading?"取消加载":reload?"应用窗口":Loaded?"卸载模型":snapshot["active"]==null?"启动模型":"切换模型";
        modelMenu.Text=Model["title"]+"   /   "+windows.Text+"    ⌄";
        load.Enabled=!working&&(idle||Loading);
        RefreshShortcut();
        models.Enabled=windows.Enabled=!working&&idle;
        history.Enabled=fresh.Enabled=attachment.Enabled=settings.Enabled=reference.Enabled=!working;
        library.Enabled=style.Enabled=!working;
        draft.ReadOnly=working&&!backgroundSave;
        send.Enabled=stop!=null||(!working&&idle);
        hero.Busy=Loading||stop!=null;
        tips.SetToolTip(modelMenu,"切换模型或打开设置");
        send.BackColor=Accent;
        send.Text=stop!=null?"■":"↑";
        string detail=error!=""?error:snapshot["error"]?.ToString()??"";
        status.ForeColor=detail==""?Muted:Color.Salmon;
        status.Text=detail!=""?detail:$"{phase}    ·    {Model["variant"]}    ·    {Model["size"]} GiB    ·    {(Loaded?snapshot["backend"]:Model["engine"])}    {summary}";
    }

    private async Task ChangeModel()
    {
        if(Loading)await Request("cancel",new{job=snapshot!["job"]!.ToString()});
        else if(Loaded&&WindowSize==snapshot!["context"]!.GetValue<int>())await Request("unload",new{});
        else await Request("start/"+Number,new{context=WindowSize,backend=engine});
        await RefreshStatus();
        ToggleModelMenu(false);
    }

    private void EditSettings()
    {
        using var form=Popup("对话设置",560,470);
        var prompt=new TextBox{BackColor=Fog,ForeColor=Ink,Multiline=true,ScrollBars=ScrollBars.Vertical,Bounds=new(20,47,520,250),
            Text=prompts.GetValueOrDefault(Number,snapshot!["default_prompt"]!.ToString())};
        LibraryMenuRenderer.DarkScrollbars(prompt);
        var cross=new CheckBox{Text="跨会话查找",Checked=recall,Bounds=new(20,312,145,33)};
        var avoid=new CheckBox{Text="防复读",Checked=guard,Bounds=new(180,312,115,33)};
        var backend=Picker(170);backend.Location=new(315,315);
        backend.Items.AddRange(["auto","strata","llama"]);backend.SelectedItem=engine;
        var apply=Chip("保存",90,true);apply.Location=new(445,408);apply.DialogResult=DialogResult.OK;
        var reset=Chip("恢复默认提示",135);reset.Location=new(20,408);
        reset.Click+=(_,_)=>prompt.Text=snapshot!["default_prompt"]!.ToString();
        form.Controls.AddRange([new Label{Text="当前模型的系统提示",Bounds=new(20,15,420,30)},prompt,cross,avoid,backend,
            new Label{Text="后端选择在下次加载时生效，设置仅保留至退出客户端。",Bounds=new(20,358,520,35),ForeColor=Muted},apply,reset]);
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        prompts[Number]=prompt.Text;recall=cross.Checked;guard=avoid.Checked;engine=backend.Text;
    }

    private Form Popup(string title,int width,int height){
        var popup=new Form{Text=title,StartPosition=FormStartPosition.CenterParent,
        ClientSize=new(width,height),ShowInTaskbar=false,Font=Font,BackColor=Studio.Rail,ForeColor=Ink,
        FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false};
        LibraryMenuRenderer.DarkTitle(popup);
        return popup;
    }
}
