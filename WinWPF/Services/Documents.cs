using WinWPF.Services.Voice;
using System.Text.RegularExpressions;
namespace WinWPF.Services;

internal sealed partial class WorkTools
{
    readonly Dictionary<string,OfficeItem> docs=new();
    sealed record OfficeItem(string Kind,object Application,object Document){
        internal void Release(bool testOnly){
            // Only close unsaved fixtures explicitly created by the isolated test runner.
            if(testOnly){
                try{
                    dynamic doc=Document;
                    if(Kind=="slides"){doc.Saved=-1;doc.Close();}
                    else if(Kind=="spreadsheet")doc.Close(false);
                    else doc.Close(0);
                    dynamic owner=Application;
                    if(Kind=="slides"&&owner.Presentations.Count==0&&owner.Windows.Count==0&&owner.Visible==0)owner.Quit();
                    if(Kind=="document"&&owner.Documents.Count==0&&!owner.Visible)owner.Quit(0);
                    if(Kind=="spreadsheet"&&owner.Workbooks.Count==0&&!owner.Visible)owner.Quit();
                }catch(COMException){}
            }
            Drop(Document);Drop(Application);
        }
    }
    string Create(string kind,Action check){
        if(docs.Count>=12)throw new UserNotice("공유 중 열린 문서 수 제한입니다.");
        var prog=kind switch{"spreadsheet"=>"Excel","slides"=>"PowerPoint","document"=>"Word",_=>throw new UserNotice("문서 형식이 잘못되었습니다.")};
        var type=Type.GetTypeFromProgID(prog+".Application")??throw new UserNotice(prog+"이 설치되어 있지 않습니다.");
        check();
        dynamic app=Activator.CreateInstance(type)!;
        dynamic? collection=null;
        try{
            check();
            if(!fixture)app.Visible=kind=="slides"?(object)(-1):true;
            collection=kind=="spreadsheet"?app.Workbooks:kind=="slides"?app.Presentations:app.Documents;
            check();
            dynamic document=kind=="slides"?collection.Add(fixture?0:-1):collection.Add();
            var id="doc"+(docs.Count+1).ToString();
            docs.Add(id,new OfficeItem(kind,(object)app,(object)document));
            return $"created {id} ({kind}) — {prog} 새 문서";
        }finally{Drop(collection);}
    }
    string Access(Reply q,Action check){
        if(!docs.TryGetValue(q.Target??"",out var local))throw new UserNotice("이 공유에서 만든 문서가 아닙니다.");
        bool write=q.Action=="documentWrite";
        string where=q.Name?.Trim()??"";
        string value=(q.Value??"").Replace("\r\n","\n");
        if(write&&(string.IsNullOrWhiteSpace(value)||value.Length>2000||value.Any(c=>c!='\n'&&char.IsControl(c))))
            throw new UserNotice("문서에 입력할 텍스트를 확인할 수 없습니다.");
        check();
        dynamic doc=local.Document;
        var seen=new List<object>();
        dynamic Keep(object o){seen.Add(o);return o;}
        try{
            string verified;
            if(local.Kind=="spreadsheet"){
                where=where.ToUpperInvariant();
                if(!Regex.IsMatch(where,@"^[A-Z]{1,3}[1-9][0-9]{0,6}$"))throw new UserNotice("단일 셀 주소가 필요합니다.");
                dynamic sheets=Keep(doc.Worksheets);
                dynamic sheet=Keep(sheets[1]);
                dynamic cell=Keep(sheet.Range[where]);
                if(write){
                    if(cell.Value2!=null||cell.HasFormula==true)throw new UserNotice("기존 셀은 덮어쓰지 않았습니다.");
                    check();cell.NumberFormat="@";check();cell.Value2=value;
                }
                verified=Convert.ToString(cell.Value2)??"";
            }else if(local.Kind=="slides"){
                if(!int.TryParse(where,out var n)||n<1||n>100)throw new UserNotice("슬라이드 번호가 범위를 벗어났습니다.");
                dynamic slides=Keep(doc.Slides);
                if(!write&&n>slides.Count)throw new UserNotice("해당 슬라이드가 없습니다.");
                while(slides.Count<n){check();Keep(slides.Add(slides.Count+1,12));}
                dynamic slide=Keep(slides[n]);
                dynamic shapes=Keep(slide.Shapes);
                if(write){
                    dynamic setup=Keep(doc.PageSetup);
                    float w=(float)setup.SlideWidth,h=(float)setup.SlideHeight;
                    float y=36;
                    int total=(int)shapes.Count;
                    for(int i=1;i<=total;i++){
                        dynamic existing=Keep(shapes[i]);
                        y=Math.Max(y,(float)existing.Top+(float)existing.Height+16);
                    }
                    if(y>h-60)throw new UserNotice("슬라이드에 남은 공간이 없습니다.");
                    check();
                    dynamic box=Keep(shapes.AddTextbox(1,36f,y,w-72f,Math.Min(100f,h-y-15f)));
                    dynamic frame=Keep(box.TextFrame);
                    dynamic range=Keep(frame.TextRange);
                    check();range.Text=value.Replace('\n','\r');
                    dynamic font=Keep(range.Font);font.Size=total==0?32f:22f;
                    verified=((string)range.Text).Replace('\r','\n');
                    if(!fixture&&doc.Windows.Count>0){check();doc.Windows[1].View.GotoSlide(n);}
                }else{
                    var texts=new List<string>();
                    for(int i=1;i<=shapes.Count;i++){
                        dynamic box=Keep(shapes[i]);
                        if(box.HasTextFrame==-1)texts.Add((string)box.TextFrame.TextRange.Text);
                    }
                    verified=string.Join("\n",texts);
                }
            }else{
                dynamic contents=Keep(doc.Content);
                if(write){
                    int end=(int)contents.End-1;
                    var added=(end>0?"\r":"")+value.Replace('\n','\r');
                    dynamic insertion=Keep(doc.Range(end,end));check();insertion.InsertAfter(added);
                    dynamic result=Keep(doc.Range(end,end+added.Length));
                    verified=((string)result.Text)[(end>0?1:0)..].Replace('\r','\n');
                }else verified=(string)contents.Text;
            }
            if(write&&verified!=value)throw new UserNotice("입력 이후 내용이 달라 재시도하지 않았습니다.");
            return JsonSerializer.Serialize(new{id=q.Target,location=where,verified=write,content=verified[..Math.Min(2000,verified.Length)]});
        }finally{for(int i=seen.Count-1;i>=0;i--)Drop(seen[i]);}
    }
}
