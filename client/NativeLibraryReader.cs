using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

internal sealed partial class NativeLibrary
{
    private int zoom=100;
    private void ResetArticle()
    {
        ClearHighlights();article.Clear();article.WordWrap=true;
        picture.Image?.Dispose();picture.Image=null;
        viewer.Hide();articleHost.Show();
        while(actions.Controls.Count>0)actions.Controls[0].Dispose();
    }

    private async Task ShowEntry(Entry row,bool selected=false)
    {
        if(section=="shelf"){
            bool pdf=row.Meta.StartsWith("PDF",StringComparison.Ordinal);
            if(selected&&pdf&&!IsNarrow)ToggleDiscussion(true);
            await ReadPage(row.Number,row.Page,selected&&pdf,selected);return;
        }
        ++readId;ResetArticle();
        pageTitle=row.Title;
        if(layout!=ReadingLayout.Index)caption.Text=pageTitle;
        if(selected&&row.Number>0)DocumentOpened?.Invoke(row.Number,row.Page,row.Title);
        margin.Bind(new ReadingSource(row.Number,row.Page,row.Title,row.Text));
        WriteArticle(row.Title,row.Meta,row.Text,false);
        if(row.Number>0)actions.Controls.Add(Command("带入对话",()=>pin(row.Number,row.Page),true));
        if(row.Topic=="论文研读")
            actions.Controls.Add(Command("本地笔记",async ()=>await Guard(()=>OpenNote(row)),true));
        foreach(Match match in Regex.Matches(row.Text,@"#(\d{1,7})(?:/(\d{1,4}))?").Take(8))
        {
            int number=int.Parse(match.Groups[1].Value);
            int page=match.Groups[2].Success?int.Parse(match.Groups[2].Value):1;
            actions.Controls.Add(Command(match.Value,async ()=>await Guard(()=>ReadPage(number,page))));
        }
    }

    private async Task OpenNote(Entry row)
    {
        var hits=await Lookup(row.Meta.Split('/').Last().Trim(),"reading","all");
        if(!ReferenceEquals(rows.SelectedItem,row))return;
        var hit=hits.FirstOrDefault(entry=>entry.Title==row.Title);
        if(hit==null){caption.Text="资料库中没有匹配此篇论文的笔记";return;}
        await ReadPage(hit.Number,hit.Page);
    }

    private void WriteArticle(string title,string label,string body,bool code)
    {
        article.SuspendLayout();
        using var heading=new Font(Font.FontFamily,15,FontStyle.Bold);
        using var subheading=new Font(Font.FontFamily,11,FontStyle.Bold);
        using var normal=new Font(code?"Consolas":"Microsoft YaHei UI",11);
        article.WordWrap=true;
        AppendText(label+"\n\n",Font,Accent);
        AppendText(title.TrimStart('#',' ')+"\n\n",heading,Ink);
        if(code)AppendText(body,normal,Ink);
        else foreach(var line in ReadingText(body).Split('\n')){
            bool mark=line.StartsWith("# ");
            bool sub=mark||line.StartsWith("## ")||line.StartsWith("### ");
            if(mark&&line.TrimStart('#',' ').Trim()==title.Trim())continue;
            AppendText((sub?line.TrimStart('#',' '):line).Replace("**","")+"\n",sub?subheading:normal,sub?Accent:Ink);
        }
        article.Select(0,0);article.ScrollToCaret();article.ResumeLayout();
    }

    private static string ReadingText(string body)
    {
        var links=new List<string>();
        var prose=Regex.Replace(body,@"\[([^\]\n]{1,200})\]\(([^)\n]{1,1024})\)",match=>{
            links.Add(match.Groups[2].Value);
            return $"{match.Groups[1].Value}〔{links.Count}〕";
        });
        if(links.Count==0)return prose;
        return prose+"\n\n## 参考来源\n"+string.Join("\n",links.Select((url,index)=>$"〔{index+1}〕 {url}"));
    }

    private void AppendText(string value,Font font,Color color)
    {
        article.Select(article.TextLength,0);
        article.SelectionFont=font;article.SelectionColor=color;
        article.SelectedText=value;
    }

    private async Task ReadPage(int number,int page,bool preview=false,bool report=true)
    {
        int ticket=++readId;
        var doc=(await Client.GetFromJsonAsync<JsonObject>($"page/{number}?page={page}"))!;
        if(ticket!=readId||IsDisposed)return;
        ResetArticle();
        var kind=doc["kind"]!.ToString();
        var text=doc["text"]!.ToString();
        preview=preview&&(bool)doc["pdf"]!;
        margin.Bind(new ReadingSource(number,page,doc["title"]!.ToString(),text));
        pageTitle=$"{doc["title"]}     ·     {doc["label"]}";
        caption.ForeColor=Quiet;
        if(indexPane.Panel1Collapsed)caption.Text=pageTitle;
        bool code=kind is "上游源码" or "可运行算子";
        WriteArticle(doc["title"]!.ToString(),$"{kind}    /    #{number}    ·    {doc["label"]}",
            (text.Length==0?"本页没有可检索文字，请查看 PDF。":text)+"\n\n"+doc["details"],code);
        actions.Controls.Add(Command("带入对话",()=>pin(number,page),true));
        if(!preview)actions.Controls.Add(Command("摘选提问",()=>{ToggleDiscussion(true);margin.FocusDraft();}));
        if((bool)doc["pdf"]!)actions.Controls.Add(Command(preview?"看文字":"看 PDF",async ()=>await Guard(()=>ReadPage(number,page,!preview))));
        AddPager(number,page,(int)doc["pages"]!,preview);
        if(section!="shelf" && rows.SelectedItem is Entry selected)
            actions.Controls.Add(Command("返回",async ()=>await Guard(()=>ShowEntry(selected))));
        AddRelated(doc["related"]!.AsArray());
        if(preview){
            actions.Controls.Add(Command("缩放",()=>{zoom=zoom==100?150:zoom==150?200:100;FitPaper();}));
            await RenderPaper(number,page,ticket);
        }
        if(report&&ticket==readId&&!IsDisposed)DocumentOpened?.Invoke(number,page,doc["title"]!.ToString());
    }

    private void AddRelated(JsonArray links)
    {
        if(links.Count==0)return;
        var menu=new ContextMenuStrip{BackColor=Fog,ForeColor=Ink,ShowImageMargin=false,Renderer=new LibraryMenuRenderer()};
        var related=Command("关联资料",()=>menu.Show(actions,Point.Empty));
        related.Disposed+=(_,_)=>menu.Dispose();
        foreach(var pair in links){
            if(!int.TryParse(pair![0]?.ToString(),out int number))continue;
            menu.Items.Add(pair[1]!.ToString(),null,async (_,_)=>await Guard(()=>ReadPage(number,1)));
        }
        actions.Controls.Add(related);
    }

    private void AddPager(int number,int page,int total,bool preview)
    {
        if(total<=1)return;
        var current=new TextBox{BorderStyle=BorderStyle.None,MaxLength=6,Text=page.ToString(),
            TextAlign=HorizontalAlignment.Center,BackColor=Fog,ForeColor=Ink,Dock=DockStyle.Fill};
        var box=new StudioFrame{Width=ScaleUnit(53),Height=ScaleUnit(35),BackColor=Fog,Padding=new Padding(4,7,4,0)};
        box.Controls.Add(current);
        var prev=Command("上一页",()=>_ = Guard(()=>ReadPage(number,page-1,preview)));prev.Enabled=page>1;
        var next=Command("下一页",()=>_ = Guard(()=>ReadPage(number,page+1,preview)));next.Enabled=page<total;
        current.KeyDown+=async (_,args)=>{
            if(args.KeyCode!=Keys.Enter)return;
            args.SuppressKeyPress=true;
            if(int.TryParse(current.Text,out int target)&&target>0&&target<=total)
                await Guard(()=>ReadPage(number,target,preview));
            else {current.Text=page.ToString();caption.Text=$"有效页码为 1 至 {total}";}
        };
        var count=new Label{Text="/ "+total,AutoSize=true,ForeColor=Quiet,Margin=new Padding(0,9,2,0)};
        actions.Controls.AddRange([prev,box,count,next]);
    }

    private async Task ImportPapers()
    {
        using var picker=new OpenFileDialog{Filter="PDF 文档|*.pdf",Multiselect=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string file in picker.FileNames)
        {
            string name=Path.GetFileName(file);
            caption.Text="正在导入  ·  "+name;
            using var stream=File.OpenRead(file);
            using var payload=new StreamContent(stream);
            payload.Headers.ContentType=new("application/pdf");
            var result=await Submit("import?name="+Uri.EscapeDataString(name),payload);
            await OpenDocumentAsync((int)result["number"]!,1);
            caption.Text=((bool)result["duplicate"]!?"库中已有":"已保存")+"  ·  "+name;
        }
    }

    private static async Task<JsonObject> Submit(string path,HttpContent body)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,path){Content=body};
        request.Headers.Add("X-Lab","chat");
        request.Headers.Add("Origin",WorkspacePaths.Library.TrimEnd('/'));
        using var response=await Client.SendAsync(request);
        var result=(await response.Content.ReadFromJsonAsync<JsonObject>())!;
        if(!response.IsSuccessStatusCode)throw new IOException(result["detail"]?.ToString()??"无法保存");
        return result;
    }

    private void FitPaper()
    {
        if(picture.Image is not Image image)return;
        int width=Math.Max(160,viewer.ClientSize.Width-22)*zoom/100;
        picture.Size=new Size(width,(int)(width*(double)image.Height/image.Width));
    }

    private async Task RenderPaper(int number,int page,int ticket)
    {
        var bytes=await Client.GetByteArrayAsync("pdf/"+number);
        if(ticket!=readId||IsDisposed)return;
        using var image=await Rasterize(bytes,page,words=>{if(ticket==readId&&!IsDisposed)pageWords=words;});
        if(ticket!=readId||IsDisposed)return;
        picture.Image=new Bitmap(image);
        articleHost.Hide();viewer.Show();viewer.AutoScrollPosition=Point.Empty;
        FitPaper();
    }

    // Existing offline PyMuPDF decodes one bounded page in memory. No script or PDF written.
    private static async Task<Bitmap> Rasterize(byte[] bytes,int page,Action<PageWord[]> acceptWords)
    {
        string python=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Programs\Python\Python310\python.exe");
        var options=new ProcessStartInfo(python){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        options.ArgumentList.Add("-I");options.ArgumentList.Add("-B");options.ArgumentList.Add("-c");
        options.ArgumentList.Add("import sys,pymupdf as m; d=m.open(stream=sys.stdin.buffer.read(),filetype='pdf'); "
            +"p=d[int(sys.argv[1])-1]; z=min(3,2300/max(p.rect.width,p.rect.height)); "
            +"import json; matrix=p.rotation_matrix; w,h=p.rect.width,p.rect.height; "
            +"blocks=[dict(X=r.x0/w,Y=r.y0/h,Width=r.width/w,Height=r.height/h,Text=a[4]) "
            +"for a in p.get_text('words',sort=True)[:50000] for r in [m.Rect(a[:4])*matrix]]; "
            +"meta=json.dumps(blocks,ensure_ascii=False).encode('utf8'); "
            +"sys.stdout.buffer.write(len(meta).to_bytes(4,'little')+meta+p.get_pixmap(matrix=m.Matrix(z,z)).tobytes('png'))");
        options.ArgumentList.Add(page.ToString());
        using var process=Process.Start(options)??throw new IOException("PDF 阅读器未启动");
        using var pixels=new MemoryStream();
        var error=process.StandardError.ReadToEndAsync();
        var reader=process.StandardOutput.BaseStream.CopyToAsync(pixels);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var timeoutGuard=timeout.Token.Register(()=>{
            try{if(!process.HasExited)process.Kill();}
            catch(InvalidOperationException) when(process.HasExited){return;}
        });
        await process.StandardInput.BaseStream.WriteAsync(bytes);
        process.StandardInput.Close();
        await Task.WhenAll(reader,process.WaitForExitAsync());
        if(process.ExitCode!=0)throw new IOException("PDF 解码失败 "+await error);
        var buffer=pixels.GetBuffer();
        int size=checked((int)pixels.Length);
        if(size<5)throw new IOException("PDF 页面不完整");
        int length=BitConverter.ToInt32(buffer);
        if(length<2||length>size-5)throw new IOException("无法读取 PDF 文字位置");
        acceptWords(System.Text.Json.JsonSerializer.Deserialize<PageWord[]>(buffer.AsSpan(4,length))??[]);
        using var png=new MemoryStream(buffer.AsSpan(4+length,size-4-length).ToArray(),false);
        using var image=new Bitmap(png);
        return new Bitmap(image);
    }

    internal async Task CheckPaperAsync()
    {
        ToggleIndex(true);
        if(rows.Items.Count>0){HoverEntry(0);HoverEntry(-1);}
        var first=(await Lookup("","pdf","all")).First();
        ToggleIndex(false);
        await ReadPage(first.Number,first.Page,false,false);
        article.Select(0,Math.Min(18,article.TextLength));
        if(margin.SelectedQuote!=article.SelectedText.Trim()||article.SelectionLength==0)
            throw new IOException("文章摘选内容未进入旁注");
        showMargin.PerformClick();
        await VerifyRest(ReadingLayout.Discussion);
        string quote=margin.SelectedQuote;
        showMargin.PerformClick();
        await VerifyRest(ReadingLayout.Page);
        if(quote!=margin.SelectedQuote||article.SelectionLength==0)throw new IOException("切换视图后选区丢失");
        await ReadPage(first.Number,first.Page,true,false);
        CheckHighlights();
        if(layout!=ReadingLayout.Discussion)showMargin.PerformClick();
        await VerifyRest(ReadingLayout.Discussion);
        margin.CheckExample();
        await VerifyRest(ReadingLayout.Discussion);
        if(IsNarrow){showMargin.PerformClick();await VerifyRest(ReadingLayout.Page);}
    }

    private void CheckHighlights()
    {
        if(picture.Image is null||picture.Image.Width<100)throw new IOException("没有读取到 PDF 图像");
        if(pageWords.Length==0)return;
        var firstLine=pageWords.Where(word=>word.Width>word.Height&&word.Height<.06f&&word.Y<.5f)
            .OrderByDescending(word=>word.Height).FirstOrDefault()??pageWords[0];
        var bounds=firstLine.Bounds(picture.ClientSize);
        int middle=(int)(bounds.Y+bounds.Height*.5f);
        region=new Rectangle(0,middle-2,picture.Width,5);
        MarkWords();
        if(markedWords.Length==0||margin.SelectedQuote!=string.Join(" ",markedWords.Select(word=>word.Text)).Trim())
            throw new IOException("PDF 选区无法定位到原文");
    }

    private async Task VerifyRest(ReadingLayout expected)
    {
        bool Settled()=>paperSlide.AtRest&&marginSlide.AtRest&&listSlide.AtRest&&margin.MotionStopped;
        for(int i=0;i<80&&!Settled();i++)await Task.Delay(16);
        if(layout!=expected||!Settled()||margin.Visible!=(expected==ReadingLayout.Discussion))
            throw new IOException($"阅读过渡未完成 · {layout} / {expected}");
    }
}
