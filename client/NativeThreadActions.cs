using System.Text.Json.Nodes;

internal sealed partial class NativeChat
{
    private ThreadDrawer? sessions;
    private StudioMotion? slideHistory;
    private bool showingThreads;
    internal bool ThreadDrawerOpen=>showingThreads && sessions?.Visible==true;
    internal float HistoryProgress=>slideHistory?.Value??0;
    private int DrawerSpace=>sessions==null?0:(int)Math.Round(sessions.Width*HistoryProgress);
    internal int ThreadRows=>sessions?.Count??0;
    internal void CloseThreads()
    {
        if(sessions==null||!showingThreads)return;
        showingThreads=false;
        slideHistory!.Go(0,155,()=>{sessions.Hide();Arrange();});
    }

    private void MoveHistory(float fraction)
    {
        if(sessions==null||IsDisposed)return;
        sessions.Left=(int)Math.Round((fraction-1)*sessions.Width);
        Arrange();
    }
    private Task ShowThreads()=>ThreadDrawerOpen?HideThreads():OpenThreadsAsync();

    private Task HideThreads()
    {
        CloseThreads();
        return Task.CompletedTask;
    }

    internal async Task OpenThreadsAsync()
    {
        ToggleModelMenu(false);showingThreads=true;
        if(sessions==null){
            sessions=new ThreadDrawer(this);
            slideHistory=new StudioMotion(this,MoveHistory);
            Controls.Add(sessions);
            Resize+=(_,_)=>sessions.Position();
        }
        sessions.Position();
        sessions.Show();
        sessions.BringToFront();
        slideHistory!.Go(1,235);
        sessions.FocusSearch();
        await sessions.Search(false);
    }

    private async Task SelectConversation(JsonObject row)
    {
        var key=row["id"]!.ToString();
        if(key!=threadId){
            await SaveDraft();
            var stored=await Request("threads/"+key);
            if(IsDisposed||!ThreadDrawerOpen)return;
            Restore(stored.AsObject());
        }
        CloseThreads();
        Navigate?.Invoke("close");
        draft.Focus();
    }

    private async Task ChangeConversation(JsonObject row,string action,string value)
    {
        string id=row["id"]!.ToString();
        var patch=new JsonObject{["revision"]=id==threadId?JsonValue.Create(revision):row["revision"]!.DeepClone()};
        if(action=="pin")patch["pinned"]=!row["pinned"]!.GetValue<bool>();
        if(action=="rename")patch["title"]=value.Trim();
        var result=await Request("threads/"+id+(action=="delete"?"/delete":"/meta"),patch);
        if(IsDisposed)return;
        if(id==threadId&&action=="delete")Restore(new());
        else if(id==threadId){
            revision=result["revision"]!.GetValue<int>();
            title=summary=result["title"]!.ToString();Arrange();PresentationChanged?.Invoke();
        }
        if(landing)await RefreshRecent();
    }
}
