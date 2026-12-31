using static WorkspacePaths;

internal sealed partial class WorkspaceHome
{
    private readonly Dictionary<string,Control> views=new();
    private readonly Dictionary<string,Task> loading=new();
    private readonly Stack<string> history=new();
    private Control? current;
    private NativeChat? chat;
    private SplitContainer? split;
    private NativeExperimentPreview? experiment;
    private NativeLibrary? reading;
    private Task? experimentLoad,readingLoad;
    private readonly Panel dockBody=new(){Dock=DockStyle.Fill,BackColor=Studio.Rail};
    private readonly Dictionary<string,Button> dockKeys=new();
    private string dock="";

    private Control CreateView(string key)=>key switch {
        "chat"=>MakeConversation(),
        "bench"=>new NativeBench(),
        "voice"=>new NativeVoice(owner),
        "computer"=>new NativeComputer(owner),
        "mathlab"=>new NativeMath(),
        "lab"=>new NativeCases(),
        _=>CreateLibrary(key)
    };

    private NativeLibrary CreateLibrary(string key)
    {
        var library=new NativeLibrary(key,PinDocument);
        if(!preview)library.DocumentOpened+=RememberDocument;
        return library;
    }

    private void RememberDocument(int number,int page,string title)
    {
        try{RecentRecord.Write(number,page,title);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){hints.Show(ex.Message,stage,2000);}
    }

    private SplitContainer MakeConversation()
    {
        split=new SplitContainer{Size=new Size(1200,740),SplitterWidth=5,Panel1MinSize=400,Panel2MinSize=380,
            BackColor=Studio.Line,Panel2Collapsed=true,SplitterDistance=644,Name="ConversationSplit"};
        chat=new NativeChat(()=>OpenPanel("paper"),()=>SelectPage("voice"));
        chat.Navigate+=NavigateFromChat;
        chat.PresentationChanged+=()=>Invalidate();
        split.Panel1.Controls.Add(chat);
        split.Panel2.BackColor=Studio.Rail;
        split.Panel2.Controls.Add(dockBody);
        var bar=new Panel{Dock=DockStyle.Top,Height=48,Padding=new(10,6,10,6),BackColor=Studio.Rail};
        AddPanelKey(bar,"close","收起",DockStyle.Right,()=>OpenPanel(""));
        AddPanelKey(bar,"paper","论文",DockStyle.Left,()=>OpenPanel("paper"));
        AddPanelKey(bar,"experiment","实验",DockStyle.Left,()=>OpenPanel("experiment"));
        split.Panel2.Controls.Add(bar);
        return split;
    }

    private void AddPanelKey(Panel bar,string key,string text,DockStyle side,Action press)
    {
        var button=new StudioButton{Dock=side,Text=text,Name="drawer-"+key,AccessibleName=text,Width=80,
            BackColor=Studio.Rail,ForeColor=Studio.Text,Font=new(Studio.Face,10),FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand};
        button.Click+=(_,_)=>press();dockKeys[key]=button;bar.Controls.Add(button);
    }

    private async void NavigateFromChat(string key)
    {
        if(key.StartsWith("doc:")){
            var path=key.Split(':');
            try{
                await SwitchPage("shelf");
                if(current is NativeLibrary reader)await reader.OpenDocumentAsync(int.Parse(path[1]),int.Parse(path[2]));
            }catch(Exception ex){ShowNotice(ex.Message,true);}
            return;
        }
        if(key is "experiment" or "paper" or "close"){
            await NavigateTo("chat");
            OpenPanel(key=="close"?"":key);
        }
        else if(key=="history")OpenChatAction("history");
        else if(key=="bench-history"){
            await NavigateTo("bench");
            if(current is NativeBench lab)await lab.SelectTab(4);
        }
        else SelectPage(key);
    }

    private async void OpenPanel(string key)
    {
        try{
            if(selected!="chat")await NavigateTo("chat");
            if(selected=="chat")await SetPanel(key);
        }
        catch(Exception error){if(!IsDisposed)ShowNotice(error.Message,true);}
    }

    private async Task SetPanel(string key)
    {
        if(split==null)return;
        bool wasClosed=split.Panel2Collapsed;
        string prior=dock;
        dockTransition.Reset();
        dock=key;
        split.Panel2Collapsed=key=="";
        if(experiment!=null)experiment.Visible=key=="experiment";
        if(reading!=null)reading.Visible=key=="paper";
        chat!.UpdateDrawer(key);
        if(key=="")return;
        if(wasClosed&&split.Width>800)split.SplitterDistance=Math.Clamp((int)(split.Width*.535),400,split.Width-385);
        foreach(var pair in dockKeys)pair.Value.BackColor=pair.Key==key?Studio.Orange:Studio.Rail;
        if(key=="experiment"){
            experiment??=new NativeExperimentPreview(()=>SelectPage("bench"));
            if(experiment.Parent==null){
                dockBody.Controls.Add(experiment);
                experiment.Moved+=()=>{if(dock=="experiment")chat!.ShowObservation(experiment);};
            }
            experiment.BringToFront();
            if(prior!=key)dockTransition.Enter(experiment,wasClosed?34:-18,0);
            if(experimentLoad?.IsFaulted==true)experimentLoad=null;
            await (experimentLoad??=experiment.LoadAsync());
            if(dock==key)chat!.ShowObservation(experiment);
        }else{
            reading??=CreateLibrary("shelf");
            if(reading.Parent==null){reading.Dock=DockStyle.Fill;dockBody.Controls.Add(reading);}
            reading.BringToFront();
            if(prior!=key)dockTransition.Enter(reading,wasClosed?34:18,0);
            if(readingLoad?.IsFaulted==true)readingLoad=null;
            await (readingLoad??=reading.LoadAsync());
        }
    }

    private async void PinDocument(int number,int page)
    {
        await NavigateTo("chat");
        if(selected=="chat"&&chat!=null){if(dock=="experiment")await SetPanel("");chat.PinDocument(number,page);}
    }

    private async Task LoadView(string key)
    {
        if(key=="bench"&&HasResearch)await EnsureBench();
        else if(key=="lab"&&!File.Exists(Path.Combine(MapRoot,"cases","index.json")))
            throw new IOException("未安装本地算例。请通过 EIKO_RESEARCH_MAP 指定含 cases 的研究库。");
        else if(key is "chat" or "shelf" or "home" or "journal")await EnsureLibrary();
        if(IsDisposed)return;
        var view=CreateView(key);
        view.Visible=false;view.Name=key;view.Dock=DockStyle.Fill;
        stage.Controls.Add(view);
        try{
            if(view is NativeBench bench)await bench.LoadAsync();
            if(view is NativeLibrary library)await library.LoadAsync();
            if(key=="chat"){await chat!.LoadAsync();chat.SetMicrophone(owner?.VoiceMic==true);}
            if(!IsDisposed)views.Add(key,view);
        }catch{view.Dispose();throw;}
    }

    internal async void SelectPage(string page)=>await NavigateTo(page);
    private async void OpenChatAction(string action)
    {
        await NavigateTo(action=="settings"?selected is "chat" or "start"?selected:"start":"chat");
        if(current==split && chat!=null)chat.InvokeAction(action);
    }

    private async Task NavigateTo(string page,bool remember=true)
    {
        if(remember&&page!=selected&&current!=null)history.Push(selected);
        try{await SwitchPage(page);}
        catch(Exception error) when(!IsDisposed){
            if(selected==page)ShowNotice("无法打开 "+Text+"\n"+error.Message,true);
        }
        catch(Exception) when(IsDisposed){}
    }

    private async Task SwitchPage(string page)
    {
        int ticket=++revision;
        string previous=selected;
        enterPage.Reset();
        Mark(page);
        string key=page=="start"?"chat":page;
        if(!views.ContainsKey(key))ShowNotice("正在打开 "+Text+"…");
        if(!loading.TryGetValue(key,out var pending))loading[key]=pending=LoadView(key);
        try{await pending;}
        finally{if(!pending.IsCompletedSuccessfully&&loading.GetValueOrDefault(key)==pending)loading.Remove(key);}
        if(ticket!=revision||IsDisposed)return;
        var view=views[key];
        if(current!=null&&current!=view)current.Hide();
        if(views.GetValueOrDefault("voice") is NativeVoice voice)voice.field.Pulse.SetVisibleRoute(page=="voice");
        chat?.hero.Pulse.SetVisibleRoute(page=="start");
        if(page!="chat")chat?.CloseThreads();
        current=view;
        view.Show();view.BringToFront();notice.Hide();
        if(previous!=page)enterPage.Enter(view,0,14);
        if(key=="chat"){
            if(page=="start")await SetPanel("");
            await chat!.ShowSurface(page=="start");
        }
        Invalidate();
    }

    private async void GoBack()
    {
        if(history.TryPop(out var page))await NavigateTo(page,false);
        else await NavigateTo("start",false);
    }
}
