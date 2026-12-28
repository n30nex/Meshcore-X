using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using SkiaSharp;
using System.Globalization;

namespace MC1.Windows.ViewModels;

internal record CardInfo(string Kind, string Region, DateTimeOffset At, string Summary, string Signal,
    PropagationRoute[] Routes, string Text = "", string Sender = "", SurveyReading[]? Samples = null);

public sealed partial class ShareCardViewModel : ViewModelBase, IDisposable
{
    private readonly CardInfo _data;
    private readonly string _radio;
    [ObservableProperty] private bool _names, _coordinates, _message;
    [ObservableProperty] private Bitmap? _preview;
    private byte[] _png = [];
    public bool HasText => _data.Text.Length != 0;
    internal ShareCardViewModel(CardInfo data, string radio)
    {
        _data = data;
        _radio = radio;
        Redraw();
    }

    partial void OnNamesChanged(bool value) => Redraw();
    partial void OnCoordinatesChanged(bool value) => Redraw();
    partial void OnMessageChanged(bool value) => Redraw();
    private void Redraw()
    {
        _png = CardDrawing.Render(_data, Names, Coordinates, Message);
        var old = Preview;
        Preview = new Bitmap(new MemoryStream(_png));
        old?.Dispose();
    }

    [RelayCommand]
    private Task Save()
    {
        var visible = _png;
        return SaveDocument("Save card", "XCAN-" + _data.At.ToString("yyyyMMdd-HHmmss") + ".png", "png", "PNG image",
            file => _radio == Core.RadioId && !Core.Messages.ScreenLocked ? AppHost.Dialogs.WriteBytes(file, visible) : Task.CompletedTask);
    }
    public void Dispose() { Preview?.Dispose(); Preview=null; _png=[]; }
    internal static async Task Show(CardInfo data, string radio)
    {
        if (radio!=Core.RadioId || Core.Messages.ScreenLocked) return;
        using var vm = new ShareCardViewModel(data,radio);
        await AppHost.Dialogs.ShowDialog(vm, "Share card", 660, 710);
    }
}

// Renders directly from the selected observations. No network, basemap request, metadata or hidden pixels.
internal static class CardDrawing
{
    internal static byte[] Render(CardInfo card, bool names, bool locations, bool text)
    {
        using var bitmap = new SKBitmap(1200,760);
        using var g = new SKCanvas(bitmap);
        g.Clear(new SKColor(4,17,29));
        var aqua=new SKColor(96,235,237);
        var lime=new SKColor(181,248,117);
        var grey=new SKColor(169,196,211);
        var white=new SKColor(245,251,255);
        using var paint=new SKPaint { IsAntialias=true };
        var font=paint;
        void Label(string value,float x,float y,float size,SKColor color,float max=1100)
        {
            paint.Color=color; font.TextSize=size;
            value=value.Replace('\r',' ').Replace('\n',' ').Trim();
            if(font.MeasureText(value)>max)
            {
                var starts=StringInfo.ParseCombiningCharacters(value);
                int n=starts.Length;
                while(n>1 && font.MeasureText(value[..starts[n-1]]+"…")>max)n--;
                value=n>0 ? value[..starts[n-1]]+"…" : "";
            }
            g.DrawText(value,x,y,paint);
        }
        Label("CANADAVERSE    /    MESHCORE-XCAN",48,64,28,aqua);
        Label(card.Region+"    "+card.At.LocalDateTime.ToString("MMM d · HH:mm:ss"),802,64,26,grey,360);
        Label(card.Kind,48,135,56,white);
        Label(card.Summary,48,186,32,lime);
        paint.Color=new SKColor(12,38,55);
        g.DrawRoundRect(new SKRect(48,216,1152,563),24,24,paint);
        var routes=card.Routes.Take(5).ToArray();
        var samples=card.Samples??[];
        var all=routes.SelectMany(x=>x.Points).Where(p=>p.Located).Select(p=>p.Location)
            .Concat(samples.Select(p=>(Lat:p.Position.Latitude,Lon:p.Position.Longitude))).ToArray();
        bool geo=locations && all.Length!=0;
        var title=geo ? "Observed positions · north up" : samples.Length>0 ? "Survey readings · oldest to newest" : "Route diagram · positions hidden";
        Label(title,76,262,25,aqua);
        if(geo)
        {
            var latitude=(all.Min(p=>p.Lat)+all.Max(p=>p.Lat))/2;
            var longitude=(all.Min(p=>p.Lon)+all.Max(p=>p.Lon))/2;
            var cos=Math.Cos(latitude*Math.PI/180);
            var scale=Math.Min(930/Math.Max(.001,cos*(all.Max(p=>p.Lon)-all.Min(p=>p.Lon))),195/Math.Max(.001,all.Max(p=>p.Lat)-all.Min(p=>p.Lat)));
            SKPoint Place(double lat,double lon)=>new((float)(600+(lon-longitude)*cos*scale),(float)(405-(lat-latitude)*scale));
            paint.Color=new SKColor(33,68,87);paint.StrokeWidth=1;
            for(int i=1;i<12;i++)g.DrawLine(60+i*90,282,60+i*90,535,paint);
            for(int i=0;i<6;i++)g.DrawLine(72,285+i*50,1128,285+i*50,paint);
            double km=0;
            foreach(var route in routes)
            {
                double length=0;
                for(int i=1;i<route.Points.Count;i++)
                {
                    var a=route.Points[i-1];var b=route.Points[i];
                    if(!a.ConnectsTo(b)) continue;
                    var p=Place(a.Location.Lat,a.Location.Lon);var q=Place(b.Location.Lat,b.Location.Lon);
                    paint.Color=aqua; paint.StrokeWidth=4; g.DrawLine(p,q,paint);
                    length+=111.195*Math.Sqrt(Math.Pow(a.Location.Lat-b.Location.Lat,2)+Math.Pow((a.Location.Lon-b.Location.Lon)*cos,2));
                }
                km=Math.Max(km,length);
            }
            if(km>0)Label($"Longest mapped segments · ~{km:N1} km",640,262,23,grey,480);
            int shown=0;
            foreach(var step in routes.SelectMany(r=>r.Points).Where(p=>p.Located).DistinctBy(p=>p.Location))
            {
                var pos=Place(step.Location.Lat,step.Location.Lon);
                paint.Color=lime;g.DrawCircle(pos,8,paint);
                if(names && shown++<6) Label(step.Name,Math.Min(940,pos.X+10),pos.Y-10,21,white,190);
            }
            foreach(var s in samples)
            {
                paint.Color=s.Result==SurveyResult.NoReply?grey:s.Result==SurveyResult.Reach?lime:aqua;
                g.DrawCircle(Place(s.Position.Latitude,s.Position.Longitude),6,paint);
            }
            if(all.Length==1)Label(FormattableString.Invariant($"{latitude:0.0000}, {longitude:0.0000}"),76,530,23,grey);
        }
        else if(samples.Length>0)
        {
            for(int i=0;i<samples.Length;i++)
            {
                var s=samples[i]; paint.Color=s.Result==SurveyResult.NoReply?grey:s.Result==SurveyResult.Reach?lime:aqua;
                var y=s.Snr is double snr ? Math.Clamp(415-6*snr,300,500):520;
                g.DrawCircle(90+i*1010f/Math.Max(1,samples.Length-1),(float)y,5,paint);
            }
            Label("SNR · unknown readings along the bottom",76,301,21,grey);
        }
        else if(routes.Length==0) Label("No receptions recorded",76,409,34,grey);
        else for(int r=0;r<routes.Length;r++)
        {
            var path=routes[r].Points;
            var hops=Math.Max(0,path.Count-2);
            var y=304+r*54;
            string line = path.Count==1 ? (names?path[0].Name:"Station") :
                names ? string.Join("  →  ",path.Select(p=>p.Name)) :
                hops==0?"Direct reception":$"Sender  →  {hops} {(hops==1?"hop":"hops")}  →  Receiver";
            Label(line,78,y+7,28,white,1045);
        }
        Label(card.Signal,48,618,30,white);
        var caption=string.Join("  ",new[]{names?card.Sender:"",text?card.Text:""}.Where(x=>x.Length>0));
        if(caption.Length>0) Label(caption,48,665,28,aqua);
        Label("canadaverse.org/meshcore-xcan",48,721,26,lime);
        Label(geo?"Locations included":"Locations hidden",872,721,23,grey,280);
        using var image=SKImage.FromBitmap(bitmap);
        using var bytes=image.Encode(SKEncodedImageFormat.Png,100);
        return bytes.ToArray();
    }
}

public sealed partial class MessageReceptionViewModel
{
    [RelayCommand]
    private Task ShareCard() => Guard(() =>
    {
        var rows=VisibleArrivals;
        var snr=rows.Where(x=>x.Snr.HasValue).Select(x=>x.Snr!.Value).ToArray();
        string levels=snr.Length==0?"":$"    ·    Best final-hop SNR {snr.Max():0.#} dB";
        var hops=rows.MaxBy(r=>r.Hops.Count)?.Hops.Count??0;
        var stats=$"{rows.Count} {(rows.Count==1?"arrival":"arrivals")}    ·    {hops} {(hops==1?"hop":"hops")} max{levels}";
        var local=rows.Count(r=>r.Local);
        var beacon=rows.Where(r=>!r.Local).DistinctBy(r=>r.ObserverId,StringComparer.OrdinalIgnoreCase).Count();
        var summary=string.Join("    ·    ",new[]{local>0?$"{local} local":"",beacon>0?$"{beacon} on Beacon":""}.Where(s=>s.Length>0));
        return ShareCardViewModel.Show(new("Packet reception",_service.Region,rows.FirstOrDefault()?.At??DateTimeOffset.Now,
            summary, stats,VisibleRoutes().ToArray(),Body,Origin), _radio);
    });
}

public sealed partial class ContactDetailViewModel
{
    [RelayCommand]
    private Task ShareNode() => Guard(() => ShareCardViewModel.Show(new("Station report",
        Core.Settings.Current.BeaconRegion??"",DateTimeOffset.Now,LastHeard,Reception.SignalLabel+"   "+Reception.TypicalSignal,
        [new PropagationRoute(Name,DateTimeOffset.Now,[new PropagationPoint(Name,Contact.Latitude,Contact.Longitude)])]),Contact.RadioId));
}
