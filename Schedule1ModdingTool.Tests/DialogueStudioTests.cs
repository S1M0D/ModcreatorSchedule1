using Microsoft.CodeAnalysis.CSharp;
using Newtonsoft.Json;
using Schedule1ModdingTool.Models;
using Schedule1ModdingTool.Services.CodeGeneration.Npc;
using Xunit;

public class DialogueStudioTests
{
    private static NpcBlueprint Vendor()
    {
        var npc = new NpcBlueprint { FirstName = "Jo", NpcId = "jo", ClassName = "Jo", OpenHour = 22,
            CloseHour = 4, ShopXP = 800, PortraitBase64 = "AQID" };
        var group = new NpcDialogueContainerBlueprint { Name = "Trade", InteractMode = NpcDialogueInteractMode.UseOnInteract };
        var entry = new NpcDialogueNodeBlueprint { NodeLabel = "ENTRY", NodeText = "Welcome" };
        entry.Choices.Add(new() { ChoiceLabel = "BUY", ChoiceText = "Buy", SaleItem = "apple",
            Price = 9, Stock = 2, RestockDays = 3, MinRelationship = 45, TargetNodeLabel = "DONE" });
        group.Nodes.Add(entry);
        group.Nodes.Add(new() { NodeLabel = "DONE", NodeText = "Thanks" });
        npc.DialogueContainers.Add(group);
        return npc;
    }

    [Fact]
    public void VendorSurvivesCopyAndSave()
    {
        var npc = JsonConvert.DeserializeObject<NpcBlueprint>(JsonConvert.SerializeObject(Vendor().DeepCopy()))!;
        Assert.True(npc.IsOpen(22));
        Assert.True(npc.IsOpen(3));
        Assert.False(npc.IsOpen(4));
        Assert.False(npc.IsOpen(15));
        var code = new NpcCodeGenerator().GenerateCode(npc);
        Assert.Contains("LoadImageRaw",code);
        Assert.Contains("TotalXP < 800",code);
        Assert.Contains("Normalized * 100f < 45",code);
        Assert.Contains("Day >= 3",code);
        Assert.Contains("Left = 2",code);
        Assert.Contains("OnNodeDisplayed(\"__Studio0\", __Studio0)",code);
        Assert.Contains("JumpTo(\"Trade\", \"DONE\"",code);
        Assert.True(code.IndexOf("Storage.AddItem",StringComparison.Ordinal) < code.IndexOf("ChangeCashBalance(-9f",StringComparison.Ordinal));
        Assert.DoesNotContain(CSharpSyntaxTree.ParseText(code).GetDiagnostics(), d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
    }

    [Fact]
    public void SimulatorHandlesStockAndRestock()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var npc = Vendor();
                npc.PortraitBase64 = "";
                var window = new Schedule1ModdingTool.Views.DialogueStudio(npc);
                T Field<T>(string name) => (T)window.FindName(name);
                void Click(System.Windows.Controls.Button b) => b.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                void Buy()
                {
                    Click(Field<System.Windows.Controls.Button>("PreviewStart"));
                    Click((System.Windows.Controls.Button)Field<System.Windows.Controls.StackPanel>("Replies").Children[0]);
                }
                var cash = Field<System.Windows.Controls.TextBox>("Cash");
                Field<System.Windows.Controls.TextBox>("Hour").Text = "23";
                Buy();
                Assert.Equal("100", cash.Text);
                Field<System.Windows.Controls.TextBox>("XP").Text = "800";
                Buy();
                Assert.Equal("Thanks", Field<System.Windows.Controls.TextBlock>("Line").Text);
                Buy();
                Buy();
                Assert.Equal("82", cash.Text);
                Field<System.Windows.Controls.TextBox>("Day").Text = "4";
                Buy();
                Assert.Equal("73", cash.Text);
                window.Close();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void InvalidStockRejected()
    {
        var npc = Vendor();
        npc.DialogueContainers[0].Nodes[0].Choices[0].Stock = 0;
        Assert.Contains(new NpcCodeGenerator().Validate(npc).Errors, x => x.Contains("stock"));
    }
}
