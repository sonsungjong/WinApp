using System.Text.RegularExpressions;
using WinWPF.Services.Voice;
namespace WinWPF.ViewModels;
internal sealed record ModelChoice(string Model,string Effort,bool Fast=true){
    internal static readonly ModelChoice Default=new("gpt-6.3-astra","medium",true);
}
internal sealed partial class MainViewModel
{
    static readonly string SettingPath=Path.Combine(VoiceEngine.Project,"model.user");
    static Dictionary<string,string[]> Catalog(){
        Dictionary<string,string[]> result=new();
        try{
            var file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex","models_cache.json");
            using var json=JsonDocument.Parse(File.ReadAllBytes(file));
            foreach(var m in json.RootElement.GetProperty("models").EnumerateArray()){
                if(m.GetProperty("visibility").GetString()!="list"||
                   !m.GetProperty("input_modalities").EnumerateArray().Any(i=>i.GetString()=="image"))continue;
                var id=m.GetProperty("slug").GetString();
                if(id==null||!Regex.IsMatch(id,@"^gpt-[a-z0-9.-]+$"))continue;
                var efforts=m.GetProperty("supported_reasoning_levels").EnumerateArray().Select(v=>v.GetProperty("effort").GetString())
                    .OfType<string>().Where(x=>x is "low" or "medium" or "high" or "xhigh" or "max" or "ultra").Distinct().ToArray();
                if(efforts.Contains("medium"))result[id]=efforts;
            }
        }catch(Exception e)when(e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException){}
        result.TryAdd(ModelChoice.Default.Model,["medium"]);
        return result;
    }
    readonly Dictionary<string,string[]> models=Catalog();
    ModelChoice choice=ModelChoice.Default;
    public string[] ModelNames=>models.Keys.ToArray();
    public string[] Efforts=>models[choice.Model];
    public string SelectedModel{
        get=>choice.Model;
        set{
            if(!Idle||value==null||!models.TryGetValue(value,out var options)||choice.Model==value)return;
            choice=new(value,options.Contains(choice.Effort)?choice.Effort:"medium",choice.Fast);
            Raise(nameof(SelectedModel));Raise(nameof(Efforts));Raise(nameof(Thinking));SaveChoice();
        }
    }
    public string Thinking{
        get=>choice.Effort;
        set{if(Idle&&value!=null&&Efforts.Contains(value)&&choice.Effort!=value){choice=choice with{Effort=value};Raise(nameof(Thinking));SaveChoice();}}
    }
    public bool Fast{
        get=>choice.Fast;
        set{if(Idle&&choice.Fast!=value){choice=choice with{Fast=value};Raise(nameof(Fast));SaveChoice();}}
    }
    public bool SelectFast=>Idle&&Route==0;
    public bool SelectModel=>Idle&&Route!=2;
    void LoadChoice(){
        try{
            if(testChannel!=null||!File.Exists(SettingPath))return;
            var saved=JsonSerializer.Deserialize<ModelChoice>(File.ReadAllText(SettingPath));
            if(saved!=null&&models.TryGetValue(saved.Model,out var items)&&items.Contains(saved.Effort))choice=saved;
        }catch(Exception ex)when(ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException){Message="저장한 모델 설정을 읽지 못했습니다.";}
    }
    void SaveChoice(){
        if(testChannel!=null)return;
        try{File.WriteAllText(SettingPath,JsonSerializer.Serialize(choice));}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){Message="모델 설정은 이번 실행에만 적용됩니다.";}
    }
}
