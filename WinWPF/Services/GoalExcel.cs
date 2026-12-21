using System.Windows.Threading;
namespace WinWPF.Services;

// No filenames or cell positions supplied by the planner: export the goal's
// ordered, verified rows to one new workbook using the existing COM apartment.
internal sealed partial class WorkTools
{
    internal async Task<string> ExportGoalTable(string[] headers,string[][] rows,Func<bool> valid,CancellationToken ct)
    {
        void Check(){ct.ThrowIfCancellationRequested();if(!valid())throw new UserNotice(InputFence.Interrupted);}
        Check();
        if(headers.Length is 0 or >16384 || headers.Any(string.IsNullOrWhiteSpace) ||
           rows.Length>=1048576 || rows.Any(r=>r==null||r.Length!=headers.Length))
            throw new UserNotice("표의 열 이름이나 행별 열 수를 확인해 주세요.");
        var matrix=new object[rows.Length+1,headers.Length];
        for(int i=0;i<=rows.Length;i++){
            ct.ThrowIfCancellationRequested();
            var row=i==0?headers:rows[i-1];
            for(int j=0;j<headers.Length;j++){
                var text=(row[j]??"").ReplaceLineEndings("\n");
                if(text.Length>32767||text.Contains('\0'))
                    throw new UserNotice("Excel 셀에 담을 수 없는 값이 있습니다. 내용을 줄이지 않고 중단했습니다.");
                matrix[i,j]=text;
            }
        }
        var dispatcher=await ready.Task.WaitAsync(ct);
        return await dispatcher.InvokeAsync(()=>WriteGoalTable(matrix,Check),DispatcherPriority.Normal,ct).Task;
    }

    string WriteGoalTable(object[,] data,Action check)
    {
        int height=data.GetLength(0),width=data.GetLength(1);
        string id="doc"+(docs.Count+1);
        var refs=new List<object>();
        dynamic Hold(object item){refs.Add(item);return item;}
        try{
            check();
            Create("spreadsheet",check);
            dynamic book=docs[id].Document;
            dynamic sheets=Hold(book.Worksheets);
            dynamic sheet=Hold(sheets[1]);
            dynamic start=Hold(sheet.Range["A1"]);
            dynamic area=Hold(start.Resize[height,width]);
            check();
            area.NumberFormat="@";
            check();
            area.Value2=data;
            check();
            object? raw=area.Value2;
            if(area.HasFormula is not false || !MatchesTable(data,raw))
                throw new UserNotice("Excel에서 원본과 다른 값이 발견되어 완료로 처리하지 않았습니다.");
            // Layout is cosmetic. Failure here must not trigger another workbook.
            try {
                check();
                dynamic header=Hold(start.Resize[1,width]);
                dynamic font=Hold(header.Font);
                font.Bold=true;
                dynamic cols=Hold(area.Columns);
                cols.AutoFit();
                for(int i=1;i<=width;i++){
                    check();
                    dynamic col=Hold(cols[i]);
                    col.ColumnWidth=Math.Clamp((double)col.ColumnWidth+2,13d,62d);
                }
                area.WrapText=true;
                dynamic bands=Hold(area.Rows);
                bands.AutoFit();
            }catch(COMException){}
            check();
            return $"Excel {id}: 데이터 {height-1}행 × {width}열, 머리글과 모든 셀 대조 완료";
        }catch(COMException e){
            throw new UserNotice($"Excel 일괄 작성 결과를 확인하지 못했습니다 (0x{e.HResult:X8}).");
        }finally{
            for(int i=refs.Count-1;i>=0;i--)Drop(refs[i]);
        }
    }

    internal static bool MatchesTable(object[,] data,object? read)
    {
        if(read is not Array a)return data.Length==1 && Equals(data[0,0],read);
        if(a.Rank!=2||a.GetLength(0)!=data.GetLength(0)||a.GetLength(1)!=data.GetLength(1))return false;
        for(int i=0;i<a.GetLength(0);i++)
            for(int j=0;j<a.GetLength(1);j++){
                var v=a.GetValue(i+a.GetLowerBound(0),j+a.GetLowerBound(1));
                if(!Equals(data[i,j],v??""))return false;
            }
        return true;
    }
}
