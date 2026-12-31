using System.Text.Json.Nodes;

internal sealed partial class NativeBench
{
    private readonly RichTextBox transcript=Reader(), analysis=Reader(), learning=Reader();
    private readonly TextBox prompt=new(){ForeColor=Ink,BackColor=Mist,BorderStyle=BorderStyle.FixedSingle,PlaceholderText="添加到正在运行的实验对话",Dock=DockStyle.Fill,MaxLength=10000,Multiline=true};
    private readonly PictureBox frame=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Mist};
    private readonly FlowLayoutPanel conversationTools=Strip(), cameraTools=Strip(), trainingTools=Strip();
    private readonly Label totals=Caption("",10,Accent,true), source=Caption("",10,Gray), update=Caption("",10,Accent,true);
    private readonly Panel curve=new(){Height=210,Dock=DockStyle.Top,BackColor=Mist};
    private readonly Panel composer=new(){Dock=DockStyle.Bottom,Height=60,Padding=new Padding(0,9,0,7)};
    private double[] losses=[];
    private string lastTranscript="";
    private readonly Panel exchangePlot=new(){Dock=DockStyle.Top,Height=96,BackColor=Mist};
    private readonly List<int> anchors=[];
    private readonly List<int> measurements=[];
    private Button actual=null!,cold=null!;
    private int hoveredTurn=-1;

    private void AddControls(FlowLayoutPanel bar,int index,params (string label,string action)[] actions)
    {
        bar.Enabled=false;
        foreach(var (label,action) in actions)
            bar.Controls.Add(ActionButton(label,async()=>
            {
                if(action=="stop" && MessageBox.Show(this,"停止当前运行？","研究工作台",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                await Submit(index,index==0?"chat/control":"control",new{action});
            }));
    }

    private static Label Banner(Label label)
    {
        label.Dock=DockStyle.Top;
        label.Height=50;
        label.BackColor=Mist;
        label.Padding=new Padding(12,0,0,0);
        return label;
    }

    private Panel Dialogue()
    {
        AddControls(conversationTools,0,("暂停","pause"),("继续","resume"),("停止","stop"));
        var controls=Strip();
        actual=ActionButton("实际问答",()=>RenderExchange(false));
        cold=ActionButton("冷重启对照",()=>RenderExchange(true));
        controls.Controls.AddRange([actual,cold]);
        controls.Controls.Add(ActionButton("写入收据",()=>Details("最近一次写入",raw.GetValueOrDefault(0)?["latest_write"])));
        conversationTools.Padding=Padding.Empty;
        conversationTools.Margin=Padding.Empty;
        controls.Controls.Add(conversationTools);
        var send=ActionButton("发送到实验",async()=>
        {
            if(!string.IsNullOrWhiteSpace(prompt.Text))await Submit(0,"chat/message",new{text=prompt.Text.Trim()},prompt);
        },true);
        send.Dock=DockStyle.Right;
        composer.Enabled=false;
        composer.Controls.Add(prompt);
        composer.Controls.Add(send);
        var body=new Panel{Dock=DockStyle.Fill,Padding=new Padding(3,15,3,0)};
        body.Controls.Add(transcript);
        body.Controls.Add(composer);
        ConfigurePlot();
        return Section(body,"多轮记忆验证",controls,exchangePlot);
    }

    private bool compare;
    private JsonArray turns=[];
    private async Task ShowDialogue(JsonNode status)
    {
        totals.Text=$"完成 {status["completed_turns"]} / {status["total_turns"]} 轮      写入 {status["write_count"]} 次      冷读 {status["evaluation"]?["completed"]} 题      {status["phase"]}";
        conversationTools.Enabled=IsLive(0) && status["state"]?.ToString() is not ("completed" or "stopped" or "failed" or "finished" or "stopping");
        composer.Enabled=conversationTools.Enabled && status["evaluation"]?["state"]?.ToString()!="running";
        conversationTools.Visible=conversationTools.Enabled;
        composer.Visible=composer.Enabled;
        var fingerprint=$"{status["run_id"]} {status["last_event_at"]} {status["state"]} {status["evaluation"]?["completed"]}";
        if(fingerprint!=lastTranscript || !IsLive(0))
        {
            var events=await ReadTurns(lifetime.Token);
            if(IsDisposed)return;
            turns=events;
            lastTranscript=fingerprint;
            RenderExchange(compare);
        }
        Ready=status["state"]!=null;
    }

    private void RenderExchange(bool evaluation)
    {
        compare=evaluation;
        actual.BackColor=evaluation?Mist:Accent;
        cold.BackColor=evaluation?Accent:Mist;
        actual.ForeColor=evaluation?Ink:Color.White;
        cold.ForeColor=evaluation?Color.White:Ink;
        hoveredTurn=-1;anchors.Clear();measurements.Clear();
        exchangePlot.Invalidate();
        transcript.Clear();
        if(!raw.TryGetValue(0,out var record))return;
        if(evaluation)
        {
            foreach(var pair in (record["evaluation"]?["results"] as JsonArray??[]).OfType<JsonObject>())
            {
                anchors.Add(transcript.TextLength);
                measurements.Add(TextOf(pair,"memory_answer").Length);
                Paragraph(transcript,TextOf(pair,"question"),$"恢复记忆    {pair["memory_answer"]}\n清空记忆    {pair["zero_answer"]}");
            }
        }
        else foreach(var turn in turns.OfType<JsonObject>().Where(row=>row["event"]?.ToString()=="turn_completed"))
        {
            anchors.Add(transcript.TextLength);
            Paragraph(transcript,$"第 {turn["revision_after"]} 轮    /    用户",TextOf(turn,"user_text"));
            var answer=turn["answer"] is JsonObject reply ? TextOf(reply,"text") : TextOf(turn,"answer");
            measurements.Add(answer.Length);
            Paragraph(transcript,"模型回答",answer);
        }
        if(transcript.TextLength==0)transcript.Text="等待实际记录。";
        TopOf(transcript);
    }

    private void ConfigurePlot()
    {
        exchangePlot.Paint+=(_,e)=>DrawExchanges(e.Graphics);
        exchangePlot.Resize+=(_,_)=>exchangePlot.Invalidate();
        exchangePlot.MouseMove+=(_,e)=>{
            int index=FindExchange(e.Location);
            if(index==hoveredTurn)return;
            hoveredTurn=index;
            exchangePlot.Cursor=index<0?Cursors.Default:Cursors.Hand;
            exchangePlot.Invalidate();
        };
        exchangePlot.MouseLeave+=(_,_)=>{hoveredTurn=-1;exchangePlot.Invalidate();};
        exchangePlot.MouseClick+=(_,e)=>{
            int index=FindExchange(e.Location);
            if(index<0 || index>=anchors.Count)return;
            transcript.Select(Math.Max(0,transcript.TextLength-1),0);
            transcript.ScrollToCaret();
            transcript.Select(anchors[index],0);
            transcript.ScrollToCaret();
            transcript.Focus();
        };
    }

    private Rectangle SeriesArea()=>new(exchangePlot.Width/2+24,34,Math.Max(1,exchangePlot.Width/2-46),
        Math.Max(1,exchangePlot.Height-48));

    private int FindExchange(Point location)
    {
        var rect=SeriesArea();
        return rect.Contains(location)&&measurements.Count>0?(int)((location.X-rect.Left)*(long)measurements.Count/rect.Width):-1;
    }

    private void DrawExchanges(Graphics canvas)
    {
        var area=SeriesArea();
        var label=new Rectangle(18,10,Math.Max(1,area.Left-44),exchangePlot.Height-20);
        TextRenderer.DrawText(canvas,totals.Text,totals.Font,label,Ink,
            TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis);
        if(measurements.Count==0)return;
        int max=Math.Max(1,measurements.Max());
        string caption=hoveredTurn>=0&&hoveredTurn<measurements.Count?
            $"第 {hoveredTurn+1} 条   ·   {measurements[hoveredTurn]} 字符   ·   点击定位":
            (compare?"恢复记忆后的回答长度":"逐轮回答长度")+"    /    字符";
        TextRenderer.DrawText(canvas,caption,Font,new Rectangle(area.X,5,area.Width,25),Gray,
            TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        float pitch=area.Width/(float)measurements.Count;
        using var blue=new SolidBrush(Accent);
        using var tint=new SolidBrush(Color.FromArgb(117,88,82));
        for(int i=0;i<measurements.Count;i++){
            float height=Math.Max(1,measurements[i]*area.Height/(float)max);
            canvas.FillRectangle(i==hoveredTurn||hoveredTurn==-1?blue:tint,area.Left+i*pitch,area.Bottom-height,
                Math.Max(1,pitch*.70f),height);
        }
    }

    private Panel Observation()
    {
        AddControls(cameraTools,1,("下一个来源","next_source"),("暂停轮换","rotation_pause"),("恢复轮换","rotation_resume"));
        var empty=Caption("观察进程未连接，暂时没有实时画面",11,Gray);
        empty.Dock=DockStyle.Fill;
        empty.TextAlign=ContentAlignment.MiddleCenter;
        frame.Controls.Add(empty);
        return Section(frame,"输入画面",cameraTools,Banner(source));
    }

    private async Task ShowFrame(JsonNode record)
    {
        source.Text=$"来源  {TextOf(record,"source_name")}       采集  {TextOf(record,"capture_fps")} FPS       设备  {TextOf(record,"device")}       状态  {TextOf(record,"state")}";
        cameraTools.Enabled=IsLive(1);
        frame.Controls[0].Visible=!IsLive(1);
        if(!IsLive(1)){ReplaceFrame(null);return;}
        var bytes=await Api.GetByteArrayAsync("frame.jpg",lifetime.Token);
        if(IsDisposed)return;
        using var encoded=new MemoryStream(bytes);
        using var decoded=Image.FromStream(encoded);
        ReplaceFrame(new Bitmap(decoded));
    }

    private void ReplaceFrame(Image? replacement)
    {
        Image? previous=frame.Image;
        frame.Image=replacement;
        previous?.Dispose();
    }

    private readonly FlowLayoutPanel questions=Strip();

    private Panel Analysis()=>Section(analysis,"观测与验证",questions);

    private void ShowQuestions(JsonNode record)
    {
        while(questions.Controls.Count>0)questions.Controls[0].Dispose();
        var study=record["exploration"];
        var tasks=study?["questions"] as JsonArray??[];
        if(tasks.Count>0)questions.Controls.Add(ActionButton("探索记录",()=>Details("探索记录",study)));
        if(!IsLive(2) || record["learning_enabled"]?.ToString()!="true" ||
            !int.TryParse(TextOf(study,"question_intent_updates"),out int count) || count<=0)return;
        foreach(var task in tasks.OfType<JsonObject>())
        {
            if(TextOf(task,"state")!="awaiting_human" || TextOf(task,"linguistic_question_form_validated")!="true")continue;
            questions.Controls.Add(ActionButton("回答 · 帧 "+TextOf(task,"frame_index"),()=>AnswerQuestion(task)));
        }
    }

    private async void AnswerQuestion(JsonNode question)
    {
        using var dialog=new Form{Text="回答探索问题",Size=new Size(540,370),ShowInTaskbar=false,
            StartPosition=FormStartPosition.CenterParent,Padding=new Padding(18),BackColor=Color.FromArgb(16,17,19),Font=Font};
        var record=Reader();
        record.Text=$"{question["source_name"]}  /  {question["track_key"]}  /  帧 {question["frame_index"]}\n\n{question["model_text"]}";
        var answer=new TextBox{ForeColor=Ink,BackColor=Mist,BorderStyle=BorderStyle.FixedSingle,MaxLength=512,Dock=DockStyle.Bottom,Height=88,Multiline=true,PlaceholderText="补充或纠正此帧的内容"};
        var send=ActionButton("提交回答并加入训练队列",()=>dialog.DialogResult=DialogResult.OK,true);
        send.Dock=DockStyle.Bottom;
        dialog.Controls.AddRange([record,answer,send]);
        LibraryMenuRenderer.DarkTitle(dialog);StudioScroll.Attach(record);
        if(dialog.ShowDialog(this)!=DialogResult.OK||string.IsNullOrWhiteSpace(answer.Text))return;
        await Submit(2,"control",new{action="answer_exploration_question",question_id=question["question_id"],answer=answer.Text.Trim()});
    }

    private void ShowAnalysis(JsonNode record)
    {
        ShowQuestions(record);
        analysis.Clear();
        Paragraph(analysis,IsLive(2)?"实时分析":"离线状态 · 不作为实时观测",TextOf(record,"status_origin"));
        foreach(var (label,key) in new[]{("画面质量","current_frame_quality"),("检测对象","current_objects"),
            ("当前策略","active_observation"),("切换历史","rotation"),("最近一次验证","last_verification"),("服务进程","service")})
            Paragraph(analysis,label,ShowValue(record[key]));
        TopOf(analysis);
    }

    private Panel Learning()
    {
        AddControls(trainingTools,3,("暂停学习","pause"),("恢复学习","resume"),("停止","stop"));
        curve.Paint+=(_,paint)=>DrawCurve(paint.Graphics);
        var body=new Panel{Dock=DockStyle.Fill,Padding=new Padding(0,12,0,0)};
        body.Controls.Add(learning);
        body.Controls.Add(curve);
        return Section(body,"参数更新与损失",trainingTools,Banner(update));
    }

    private void ShowLearning(JsonNode record)
    {
        trainingTools.Enabled=IsLive(3);
        var latest=record["last_update"];
        update.Text=$"更新  {TextOf(record,"live_updates")}      总损失  {TextOf(latest,"loss")}      重建  {TextOf(latest,"reconstruction_loss")}      梯度范数  {TextOf(latest,"gradient_norm")}";
        var events=(record["history"] as JsonArray??[]).OfType<JsonObject>().ToArray();
        losses=events.Where(row=>row["loss"] is JsonValue value && value.TryGetValue<double>(out _))
            .Select(row=>row["loss"]!.GetValue<double>()).Where(double.IsFinite).ToArray();
        curve.Invalidate();
        learning.Clear();
        Paragraph(learning,"\n最新更新与模块梯度",ShowValue(latest));
        foreach(var row in events.TakeLast(18).Reverse())Paragraph(learning,TextOf(row,"event"),ShowValue(row));
        TopOf(learning);
    }

    private void DrawCurve(Graphics canvas)
    {
        using var grid=new Pen(Color.FromArgb(51,51,55));
        using var path=new Pen(Accent,2.5f);
        var bounds=Rectangle.Inflate(curve.ClientRectangle,-24,-26);
        if(bounds.Width<1)return;
        if(losses.Length<2)
        {
            TextRenderer.DrawText(canvas,"至少需要两条实际更新记录才能绘制损失曲线",Font,bounds,Gray);
            return;
        }
        for(int i=0;i<5;i++)canvas.DrawLine(grid,bounds.Left,bounds.Top+i*bounds.Height/4,bounds.Right,bounds.Top+i*bounds.Height/4);
        double minimum=losses.Min(),maximum=losses.Max();
        canvas.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        canvas.DrawLines(path,losses.Select((loss,index)=>new PointF(bounds.Left+bounds.Width*(float)index/(losses.Length-1),
            bounds.Bottom-bounds.Height*(float)((loss-minimum)/Math.Max(1e-12,maximum-minimum)))).ToArray());
        TextRenderer.DrawText(canvas,$"总损失    {minimum:G4} – {maximum:G4}     {losses.Length} 条",Font,new Point(18,1),Gray);
    }

}
