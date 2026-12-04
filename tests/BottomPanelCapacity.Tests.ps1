# Windows PowerShell 5.1; exercise the exact production capacity helper without a UI.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'AppShelf.cs'))
$start = $source.IndexOf('    internal static class BottomPanelCapacity')
$end = $source.IndexOf('    public sealed partial class MainWindow : Window', $start)
if ($start -lt 0 -or $end -le $start) { throw 'Capacity helper boundary missing' }
$helper = 'using System; using System.Collections.Generic; namespace AppShelf { ' + $source.Substring($start, $end-$start) + ' }'
$test = @'
namespace AppShelf {
public static class FooterCapacityTests {
    static int count;
    static void Equal(int actual,int expected,string label) {
        if(actual!=expected) throw new Exception(label+": expected "+expected+", got "+actual);
        count++;
    }
    static double Button(int hidden) { return hidden>=10 ? 72 : 64; }
    public static void Run() {
        double[] cards={80,90,70,60};
        Equal(BottomPanelCapacity.VisibleCount(300,cards,Button),4,"exact all fit");
        Equal(BottomPanelCapacity.VisibleCount(299,cards,Button),2,"reserve actual button");
        Equal(BottomPanelCapacity.VisibleCount(234,cards,Button),2,"exact prefix and button");
        Equal(BottomPanelCapacity.VisibleCount(233.99,cards,Button),1,"fractional boundary");
        Equal(BottomPanelCapacity.VisibleCount(0,cards,Button),0,"zero space");
        Equal(BottomPanelCapacity.VisibleCount(70,new[]{200.0,2.0,2.0},Button),0,"never reorder smaller later item");
        Equal(BottomPanelCapacity.VisibleCount(0,new double[0],Button),0,"empty");
        Equal(BottomPanelCapacity.VisibleCount(Double.PositiveInfinity,cards,Button),4,"unconstrained measure");
        Equal(BottomPanelCapacity.VisibleCount(Double.NaN,cards,Button),0,"unknown available width");
        double[] many=new double[12]; for(int i=0;i<many.Length;i++)many[i]=40;
        Equal(BottomPanelCapacity.VisibleCount(111,many,Button),0,"two-digit overflow");
        Equal(BottomPanelCapacity.VisibleCount(112,many,Button),1,"two-digit exact width");
        Equal(BottomPanelCapacity.VisibleCount(184,many,Button),3,"one-digit overflow");
        int previous=0;
        for(int width=0;width<=500;width++) {
            int visible=BottomPanelCapacity.VisibleCount(width,many,Button);
            if(visible<previous)throw new Exception("visible count decreased while widening");
            if(visible>0 && visible<many.Length && visible*40+Button(many.Length-visible)>width)
                throw new Exception("capacity exceeds viewport");
            previous=visible;
        }
        count++;
        bool rejected=false;
        try { BottomPanelCapacity.VisibleCount(100,new[]{Double.NaN},Button); }
        catch(ArgumentOutOfRangeException) { rejected=true; }
        if(!rejected)throw new Exception("invalid measurement accepted");
        count++;
        Console.WriteLine("PASS adaptive footer capacity: "+count+" cases");
    }
}
}
'@
Add-Type -TypeDefinition ($helper + "`n" + $test) -ErrorAction Stop
[AppShelf.FooterCapacityTests]::Run()
