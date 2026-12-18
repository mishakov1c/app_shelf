# Windows PowerShell 5.1; exercise the exact production capacity helper without a UI.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'AppShelf.cs'))
$start = $source.IndexOf('    internal static class BottomPanelCapacity')
$end = $source.IndexOf('    public sealed partial class MainWindow : Window', $start)
if ($start -lt 0 -or $end -le $start) { throw 'Capacity helper boundary missing' }
$helper = 'using System; using System.Collections.Generic; using System.Windows; using System.Windows.Controls; using System.Windows.Media; namespace AppShelf { ' + $source.Substring($start, $end-$start) + ' }'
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
        var more=new Button {Width=64,Height=32};
        var strip=new AdaptiveFooterStrip(more,delegate(int n){return "More "+n;},40);
        var first=new Button {Width=72,Height=32,Margin=new Thickness(0,0,8,0),Content="First"};
        var second=new Button {Width=82,Height=32,Margin=new Thickness(0,0,8,0),Content="Second"};
        var third=new Button {Width=62,Height=32,Margin=new Thickness(0,0,8,0),Content="Third"};
        var fourth=new Button {Width=52,Height=32,Margin=new Thickness(0,0,8,0),Content="Fourth"};
        strip.Children.Add(first);strip.Children.Add(second);strip.Children.Add(third);strip.Children.Add(fourth);
        IList<UIElement> overflow=null;
        strip.OverflowRequested+=delegate(IList<UIElement> items){overflow=items;};
        Layout(strip,234);
        Equal(strip.Children.Count,5,"all original controls retained");
        Equal(strip.DividerCount,1,"divider only between the two shown indicators");
        if(first.Visibility!=Visibility.Visible||second.Visibility!=Visibility.Visible||
            third.Visibility!=Visibility.Hidden||fourth.Visibility!=Visibility.Hidden||
            more.Visibility!=Visibility.Visible||!Object.Equals(more.Content,"More 2"))
            throw new Exception("compact prefix or overflow count incorrect");
        more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if(overflow==null||overflow.Count!=2||overflow[0]!=third||overflow[1]!=fourth)
            throw new Exception("overflow did not expose original card identities");
        Layout(strip,400);
        Equal(strip.DividerCount,3,"dividers do not occupy space as controls");
        if(third.Visibility!=Visibility.Visible||fourth.Visibility!=Visibility.Visible||more.Visibility!=Visibility.Hidden)
            throw new Exception("widening did not restore indicators");
        Layout(strip,100);
        Equal(strip.DividerCount,0,"no divider for hidden indicators");
        if(first.Visibility!=Visibility.Hidden||more.Visibility!=Visibility.Visible||!Object.Equals(more.Content,"More 4"))
            throw new Exception("narrow layout must preserve all overflow access");
        strip.Children.Remove(first);
        if(first.Visibility!=Visibility.Visible)throw new Exception("removed card retained overflow hiding");
        Layout(strip,400);
        strip.ClearCards();Layout(strip,400);
        Equal(strip.Children.Count,1,"clear retains overflow button only");
        if(more.Visibility!=Visibility.Hidden)throw new Exception("empty strip shows overflow");
        Console.WriteLine("PASS actual WPF adaptive strip: original card identity, hide, restore, count, detach and clear");

    }
    static void Layout(AdaptiveFooterStrip strip,double width) {
        strip.InvalidateMeasure();
        strip.Measure(new Size(width,40));
        strip.Arrange(new Rect(0,0,width,40));
    }
}
}
'@
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$refs = @('System.dll','System.Core.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\UIAutomationTypes.dll','WPF\UIAutomationProvider.dll') | ForEach-Object { Join-Path $framework $_ }
Add-Type -TypeDefinition ($helper + "`n" + $test) -ReferencedAssemblies $refs -ErrorAction Stop
[AppShelf.FooterCapacityTests]::Run()
