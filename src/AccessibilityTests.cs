using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace EquipLink;

/// <summary>
/// Checks that every visible control a person or an automation tool can operate has a
/// UI Automation name, so screen readers and desktop agents can find it by name.
/// Uses an offscreen window with demo data; nothing is connected.
/// </summary>
public static class AccessibilityTests
{
    public static async Task RunAsync()
    {
        if(!App.IsTesting)throw new InvalidOperationException("Accessibility tests run only in an explicit test run.");
        Directory.CreateDirectory(AppPaths.Root);
        var report=new StringBuilder();int failures=0;
        void Check(string label,bool ok){if(!ok)failures++;report.AppendLine((ok?"PASS: ":"FAIL: ")+label);}
        var data=AppStore.Demo();data.Settings.AutoStartX=false;
        data.FtpSites=[new FtpSite{Name="TEST FTP",Host="192.0.2.50",Username="guest"}];
        var window=new MainWindow(data){Width=1440,Height=940,Left=-30000,Top=-30000,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false};
        async Task Settle(){await window.Dispatcher.InvokeAsync(()=>window.UpdateLayout(),DispatcherPriority.ApplicationIdle);await Task.Delay(150);}
        void CheckView(string view)
        {
            var unnamed=Unnamed(window).ToList();
            Check($"{view}: every visible control has an automation name ({Interactive(window).Count()} checked)",unnamed.Count==0);
            foreach(var item in unnamed)report.AppendLine("    unnamed: "+item);
            var ids=Interactive(window).Select(AutomationId).Where(id=>id.Length>0).ToList();
            var duplicates=ids.GroupBy(id=>id).Where(g=>g.Count()>1).Select(g=>g.Key).ToList();
            Check($"{view}: automation IDs are unique ({ids.Count} set)",duplicates.Count==0);
            foreach(var id in duplicates)report.AppendLine("    duplicate id: "+id);
        }
        void CheckIds(string view,params string[] required)
        {
            var present=Interactive(window).Select(AutomationId).ToHashSet();
            var missing=required.Where(id=>!present.Contains(id)).ToList();
            Check($"{view}: stable automation IDs present ({string.Join(", ",required)})",missing.Count==0);
            foreach(var id in missing)report.AppendLine("    missing id: "+id);
        }
        try
        {
            window.Show();await Settle();
            CheckView("Terminal home");
            CheckIds("Terminal home","TerminalModeButton","FtpModeButton","ViModeButton","SidebarToggle","AddEquipmentButton","EquipmentSearch","EquipmentGroupFilter","EquipmentList","SettingsButton","HomeButton","QuickConnectButton","LayoutSingle","LayoutGrid");
            window.ShowFtpForTest(true);await Settle();
            CheckView("FTP workspace");
            CheckIds("FTP workspace","AddFtpSiteButton","FtpSiteMenuButton","FtpSiteSearch","FtpSites","FtpDirectoryTree","FtpSourceChoice","FtpLocalAddress","FtpLocalFiles","FtpLocalSearch","FtpLocalDelete","FtpRemoteAddress","FtpRemoteFiles","FtpRemoteSearch","FtpRemoteDelete");
            window.ShowViForTest(true);await Settle();
            CheckView("Practice · vi");
            CheckIds("Practice","PracticeLessons");
            window.ViWorkspaceForTest!.SelectTrackForTest(true);await Settle();
            CheckView("Practice · terminal commands");
            window.ShowFtpForTest(false);await Settle();
            CheckView("Terminal home again");
        }
        catch(Exception exception){failures++;report.AppendLine("FAIL: "+exception);}
        finally
        {
            File.WriteAllText(Path.Combine(AppPaths.Root,"a11y-test-report.txt"),report.ToString());
            window.Close();
        }
        if(failures>0)throw new InvalidOperationException(failures+" accessibility checks failed");
    }

    /// <summary>Controls a user operates directly. Template parts (scroll bar arrows, a combo box's inner text box) are named by their owner.</summary>
    internal static IEnumerable<FrameworkElement> Interactive(DependencyObject root)=>Walk(root).OfType<FrameworkElement>()
        .Where(e=>e is ButtonBase or TextBox or PasswordBox or ComboBox or ListBox or TreeView or Slider or Selector && e.TemplatedParent==null && e.IsVisible);

    /// <summary>What UI Automation reports: AutomationProperties.AutomationId, else the element name.</summary>
    internal static string AutomationId(FrameworkElement element)=>UIElementAutomationPeer.CreatePeerForElement(element)?.GetAutomationId()??"";

    internal static IEnumerable<string> Unnamed(DependencyObject root)
    {
        foreach(var element in Interactive(root))
        {
            string name=UIElementAutomationPeer.CreatePeerForElement(element)?.GetName()??"";
            // An icon font glyph (private use area) is a name only in appearance.
            if(name.Any(c=>!char.IsWhiteSpace(c) && c is < '\uE000' or > '\uF8FF'))continue;
            yield return Describe(element)+(name.Length>0?" · glyph-only name":"");
        }
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        var stack=new Stack<DependencyObject>();stack.Push(root);
        while(stack.Count>0)
        {
            var current=stack.Pop();yield return current;
            int count=current is Visual or System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetChildrenCount(current):0;
            for(int i=count-1;i>=0;i--)stack.Push(VisualTreeHelper.GetChild(current,i));
        }
    }

    private static string Describe(FrameworkElement element)
    {
        var parts=new List<string>{element.GetType().Name};
        if(element.Name.Length>0)parts.Add("x:Name="+element.Name);
        if(element.ToolTip is string tip)parts.Add("tooltip="+tip);
        if(element is ContentControl{Content:TextBlock text})parts.Add("glyph/text="+string.Join(" ",text.Text.Select(c=>c<0x2000?c.ToString():$"U+{(int)c:X4}")));
        for(DependencyObject? parent=VisualTreeHelper.GetParent(element);parent!=null;parent=VisualTreeHelper.GetParent(parent))
        {
            if(parent is FrameworkElement p && UIElementAutomationPeer.CreatePeerForElement(p)?.GetName() is {Length:>0} name){parts.Add("inside \""+name+"\" ("+p.GetType().Name+")");break;}
            if(parent is FrameworkElement{Name.Length:>0} named){parts.Add("inside x:Name="+named.Name);break;}
        }
        return string.Join(" · ",parts);
    }
}
