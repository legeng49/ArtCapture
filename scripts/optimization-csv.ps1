param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
      [ValidateRange(1,1000000)][int]$Points=50000,[switch]$BenchmarkOnly)
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe))
$temp=[IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-CsV-'+[guid]::NewGuid())))
# C# keeps test data generation and bitwise verification outside the measured calls.
Add-Type -TypeDefinition @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
public static class CsvOptimizationCheck {
    static object Get(object r,string n) { return r.GetType().GetField(n).GetValue(r); }
    static void Set(object r,string n,object v) { r.GetType().GetField(n).SetValue(r,v); }
    static void Require(bool ok,string text) { if(!ok) throw new Exception(text); }
    static string Hash(string path) {
        using(var fs=File.OpenRead(path)) using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-","");
    }
    public static string Run(Assembly a,string directory,int points) {
        Type rt=a.GetType("ArtCapture.StoredRecord",true);
        IList input=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rt));
        var import=a.GetType("ArtCapture.CsvImport",true).GetMethod("Read");
        var export=a.GetType("ArtCapture.MainForm",true).GetMethod("WriteRecords",BindingFlags.Static|BindingFlags.NonPublic);
        var filenames=new List<string>();
        for(int card=5;card>=1;--card) {
            var r=Activator.CreateInstance(rt,true);
            Set(r,"CardIndex",card); Set(r,"RoundNumber",3); Set(r,"TotalPoints",points); Set(r,"SampleCount",points);
            Set(r,"SampleRateHertz",100000000-card); Set(r,"PreTriggerPoints",points/3);
            Set(r,"Channels",new List<int>{0,2,4,6});
            var data=new double[4][];
            for(int c=0;c<data.Length;c++) {
                data[c]=new double[points];
                for(int i=0;i<points;i++) data[c][i]=(card*100+c*10)+((i%10001)-5000)*0.012345678901234;
            }
            Set(r,"Samples",data); input.Add(r);
            filenames.Add(Path.Combine(directory,"第"+card+"槽_第3轮.csv"));
        }
        object[] args={input,directory,"本轮",3};
        var timer=Stopwatch.StartNew(); object outcome=export.Invoke(null,args); timer.Stop();
        long write=timer.ElapsedMilliseconds;
        int written=(int)outcome.GetType().GetField("WrittenCount").GetValue(outcome);
        string status=(string)outcome.GetType().GetField("Status").GetValue(outcome);
        Require(written==5 && status=="本轮导出 5 个文件。",status);
        timer.Restart(); IList result=(IList)import.Invoke(null,new object[]{filenames.ToArray()}); timer.Stop();
        long read=timer.ElapsedMilliseconds;
        Require(result.Count==5,"card count");
        for(int i=0;i<5;i++) {
            var r=result[i];var origin=input[4-i];
            Require((int)Get(r,"CardIndex")==i+1 && (int)Get(r,"RoundNumber")==3 &&
                    (int)Get(r,"TotalPoints")==points && (int)Get(r,"PreTriggerPoints")==points/3 &&
                    (int)Get(r,"SampleRateHertz")==100000000-(i+1) &&
                    ((List<int>)Get(r,"Channels")).SequenceEqual(new[]{0,2,4,6}),"identity, timing or channels");
            var actual=(double[][])Get(r,"Samples");var expected=(double[][])Get(origin,"Samples");
            for(int c=0;c<4;c++) for(int j=0;j<points;j++)
                if(BitConverter.DoubleToInt64Bits(actual[c][j])!=BitConverter.DoubleToInt64Bits(expected[c][j]))
                    throw new Exception("voltage roundtrip");
            string p=filenames[4-i];string json=File.ReadAllText(Path.ChangeExtension(p,".artcapture.json"));
            Require(json.Contains(Hash(p)),"sidecar digest");
        }
        outcome=export.Invoke(null,args);
        status=(string)outcome.GetType().GetField("Status").GetValue(outcome); int last=-1;
        foreach(var p in filenames) {int index=status.IndexOf(Path.GetFileName(p),StringComparison.Ordinal);
            Require(index>last,"unstable failure order: "+status); last=index;}
        var bad=Path.Combine(directory,"bad.csv");
        File.WriteAllText(bad,"第1张卡,第1轮\r\n采样点序号,CH0(mV)\r\n0,NaN\r\n",new UTF8Encoding(true));
        foreach(var group in new[]{new[]{filenames[0],filenames[0]},new[]{bad}}){
            bool rejected=false;
            try { import.Invoke(null,new object[]{group}); }
            catch(TargetInvocationException ex) { rejected=ex.InnerException is InvalidDataException; }
            Require(rejected,"invalid file accepted or incorrect exception type");
        }
        if(points==1000000) {
            // The valid set used every one of the 20M cells. Give one card a fifth channel.
            string added=Path.Combine(directory,"over-budget.csv");
            using(var source=File.OpenText(filenames[0]))
            using(var writer=new StreamWriter(added,false,Encoding.UTF8,65536)) {
                writer.WriteLine(source.ReadLine());writer.WriteLine(source.ReadLine()+",CH7(mV)");
                string line;while((line=source.ReadLine())!=null)writer.WriteLine(line+",0");
            }
            string[] over=filenames.ToArray();over[0]=added;
            bool rejected=false;
            try { import.Invoke(null,new object[]{over}); }
            catch(TargetInvocationException ex) { rejected=ex.InnerException is InvalidDataException && ex.InnerException.Message.Contains("20,000,000"); }
            Require(rejected,"20M cell cap not enforced");
        }
        return string.Format("CSV OK {0} 5 cards x 4 channels x {1} points: write={2}ms read={3}ms; samples matched bitwise, SHA-256 and ordered errors verified",
            a.GetName().Version,points,write,read);
    }
}
'@
function Test-ImportClose([string]$file) {
    Add-Type -AssemblyName System.Windows.Forms,System.Drawing
    $flags=[Reflection.BindingFlags]'Instance,NonPublic'
    foreach($method in 'Dispose','Close') {
        $req=[Activator]::CreateInstance($assembly.GetType('ArtCapture.LaunchRequest'),$true)
        $req.Simulate=$true
        $req.Cards=5
        $session=$assembly.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
        $form=[Activator]::CreateInstance($assembly.GetType('ArtCapture.MainForm'),@($session))
        try {
            $null=$form.Handle
            $task=$form.GetType().GetMethod('LoadCsvFiles',$flags).Invoke($form,@(,[string[]]@($file)))
            $form.$method()
            $clock=[Diagnostics.Stopwatch]::StartNew()
            while(!$task.IsCompleted -or !$form.IsDisposed) {
                [Windows.Forms.Application]::DoEvents()
                if($clock.Elapsed.TotalSeconds -gt 30) {throw "Import did not finish during $method"}
                Start-Sleep -Milliseconds 10
            }
            $null=$task.GetAwaiter().GetResult()
            if($form.GetType().GetField('loadingCsv',$flags).GetValue($form) -or
               $form.GetType().GetField('activeExports',$flags).GetValue($form) -ne 0) {throw "Unfinished CSV state after $method"}
        } finally { $form.Dispose() }
    }
    'CSV async close/dispose OK'
}
try {
    [CsvOptimizationCheck]::Run($assembly,$temp.FullName,$Points)
    if(!$BenchmarkOnly) { Test-ImportClose (Join-Path $temp.FullName '第1槽_第3轮.csv') }
}
finally { $temp.Delete($true) }
