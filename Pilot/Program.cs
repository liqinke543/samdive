using System;
using System.Windows.Forms;
static class Pilot {
    [STAThread] static void Main() {
        Application.EnableVisualStyles();
        var f=new Form {Text="Samdive Pilot",Width=500,Height=320,FormBorderStyle=FormBorderStyle.FixedSingle,MaximizeBox=false,Opacity=0.99};
        var tabs=new TabControl{Dock=DockStyle.Fill};
        foreach(var name in new[]{"概览","趋势"}) {
            var page=new TabPage(name);
            page.Controls.Add(new Label{Text=name=="概览"?"夏季周报 · 合成数据":"六月 12　七月 18　八月 21",AutoSize=true,Left=28,Top=40});
            tabs.TabPages.Add(page);
        }
        f.Controls.Add(tabs);
        Application.Run(f);
    }
}
