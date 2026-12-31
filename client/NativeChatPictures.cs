using System.Net.Http;
using System.Text.Json.Nodes;
using System.Drawing.Imaging;

internal sealed partial class NativeChat
{
    private async Task AddPictures()
    {
        using var picker=new OpenFileDialog{Multiselect=true,Filter="图片|*.png;*.jpeg;*.jpg;*.webp;*.bmp"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        await DropPictures(picker.FileNames);
    }

    private async Task DropPictures(string[] files)
    {
        foreach(var file in files){
            if(Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".webp" or ".bmp" or ".jpg" or ".jpeg"))
                throw new IOException("请拖入图片，论文请在知识库导入。");
            if(new FileInfo(file).Length>32*1024*1024)throw new IOException("图片超过 32 MiB");
            var mime=Path.GetExtension(file).ToLowerInvariant() switch{
                ".png"=>"image/png",".webp"=>"image/webp",".bmp"=>"image/bmp",_=>"image/jpeg"};
            await Upload(Path.GetFileName(file),mime,await File.ReadAllBytesAsync(file));
        }
    }

    private async Task PasteImage()
    {
        using var image=Clipboard.GetImage();
        if(image==null)return;
        using var stream=new MemoryStream();image.Save(stream,ImageFormat.Png);
        await Upload("剪贴板.png","image/png",stream.ToArray());
    }

    private async Task Upload(string name,string mime,byte[] bytes)
    {
        if(images.Count>=8)throw new IOException("每条消息最多附加八张图片");
        using var body=new ByteArrayContent(bytes);
        body.Headers.ContentType=new(mime);
        images.Add(await Request("images?name="+Uri.EscapeDataString(name),body));
        Schedule();await RenderImages();
        if(!Model!["vision"]!.GetValue<bool>())summary="请切换图文模型后发送";
    }

    private void ClearPreviews()
    {
        foreach(var image in thumbnails.Controls.OfType<PictureBox>().ToArray()){
            image.Image?.Dispose();image.Dispose();
        }
    }

    private async Task ShowPhotos()
    {
        using var form=Popup("历史图片",740,520);
        var list=new ListBox{ForeColor=Ink,BackColor=Fog,Dock=DockStyle.Left,Width=185,HorizontalScrollbar=true};
        LibraryMenuRenderer.DarkScrollbars(list);
        var large=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom};
        foreach(var row in turns.OfType<JsonNode>())
            if(row["images"] is JsonArray pictures)
                foreach(var picture in pictures.OfType<JsonNode>())
                    list.Items.Add(new Choice(picture["name"]!.ToString(),picture));
        form.Controls.AddRange([large,list]);
        list.SelectedIndexChanged+=async (_,_)=>{
            if(list.SelectedItem is not Choice selected)return;
            try{
                var bytes=await Http.GetByteArrayAsync("images/"+selected.Record["id"]);
                if(form.IsDisposed||!ReferenceEquals(list.SelectedItem,selected))return;
                using var stream=new MemoryStream(bytes);
                using var photo=Image.FromStream(stream);
                large.Image?.Dispose();large.Image=new Bitmap(photo);
            }
            catch(Exception issue){if(!form.IsDisposed)form.Text=issue.Message;}
        };
        if(list.Items.Count>0)list.SelectedIndex=0;
        await Task.Yield();
        form.ShowDialog(this);
        large.Image?.Dispose();
    }

    private async Task RenderImages()
    {
        ClearPreviews();thumbnails.Visible=images.Count>0;
        var current=images;
        foreach(var picture in current.OfType<JsonNode>().ToArray()){
            try{
                var bytes=await Http.GetByteArrayAsync("images/"+picture["id"]+"?thumb=true");
                if(IsDisposed||current!=images)return;
                using var stream=new MemoryStream(bytes);
                using var original=Image.FromStream(stream);
                var view=new PictureBox{Width=50,Height=50,Image=new Bitmap(original),SizeMode=PictureBoxSizeMode.Zoom,
                    Cursor=Cursors.Hand,AccessibleName="移除 "+picture["name"]};
                view.Click+=(_,_)=>{
                    if(working)return;
                    images.Remove(picture);view.Image.Dispose();view.Dispose();Schedule();
                    thumbnails.Visible=images.Count>0;
                };
                thumbnails.Controls.Add(view);
            }
            catch(Exception issue){error=issue.Message;}
        }
    }
}
