using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Schedule1ModdingTool.Models;
using Schedule1ModdingTool.Services.CodeGeneration.Npc;

namespace Schedule1ModdingTool.Views;

public partial class DialogueStudio : Window
{
    private readonly NpcBlueprint npc;
    private readonly Dictionary<NpcDialogueChoiceBlueprint,(int Day,int Left)> stock = new();
    private NpcDialogueContainerBlueprint? Group => Groups.SelectedItem as NpcDialogueContainerBlueprint;
    private NpcDialogueNodeBlueprint? Node => Nodes.SelectedItem as NpcDialogueNodeBlueprint;

    public DialogueStudio(NpcBlueprint npc)
    {
        this.npc = npc;
        InitializeComponent();
        Mode.ItemsSource = Enum.GetValues<NpcDialogueInteractMode>();
        DataContext = npc;
        Groups.ItemsSource = npc.DialogueContainers;
        Groups.SelectedIndex = 0;
        try { ShowPortrait(); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void ShowPortrait()
    {
        Face.Source = null;
        if (npc.PortraitBase64.Length == 0) return;
        using var stream = new MemoryStream(Convert.FromBase64String(npc.PortraitBase64));
        Face.Source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    private void Portrait(object sender, RoutedEventArgs e)
    {
        var file = new OpenFileDialog { Filter = "Portrait|*.jpg;*.jpeg;*.png" };
        if (file.ShowDialog(this) != true) return;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(file.FileName);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 256;
            image.EndInit();
            if (image.PixelHeight > 1024) throw new InvalidDataException("Choose a less elongated image.");
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var stream = new MemoryStream();
            png.Save(stream);
            npc.PortraitBase64 = Convert.ToBase64String(stream.ToArray());
            ShowPortrait();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    private void ClearPortrait(object sender, RoutedEventArgs e)
    {
        npc.PortraitBase64 = "";
        ShowPortrait();
    }

    private void ChangeGroup(object sender, RoutedEventArgs e)
    {
        Nodes.ItemsSource = Group?.Nodes;
        Nodes.SelectedItem = Group?.Nodes.FirstOrDefault();
        Replies.Children.Clear();
        Line.Text = Status.Text = "";
    }

    private void AddGroup(object sender, RoutedEventArgs e)
    {
        int i = 1;
        while (npc.DialogueContainers.Any(x => x.Name == $"Talk{i}")) i++;
        var group = new NpcDialogueContainerBlueprint {
            Name = $"Talk{i}", AllowExit = true,
            InteractMode = npc.DialogueContainers.Count == 0 ? NpcDialogueInteractMode.UseOnInteract : NpcDialogueInteractMode.None
        };
        group.Nodes.Add(new() { NodeLabel = "ENTRY", NodeText = "Hello!" });
        npc.DialogueContainers.Add(group);
        Groups.SelectedItem = group;
        Nodes.SelectedItem = group.Nodes[0];
    }

    private void AddNode(object sender, RoutedEventArgs e)
    {
        if (Group == null) { AddGroup(sender,e); return; }
        int i = 1;
        while (Group.Nodes.Any(x => x.NodeLabel == $"NODE_{i}")) i++;
        var node = new NpcDialogueNodeBlueprint { NodeLabel = Group.Nodes.Count == 0 ? "ENTRY" : $"NODE_{i}" };
        Group.Nodes.Add(node);
        Nodes.SelectedItem = node;
    }

    private void RemoveNode(object sender, RoutedEventArgs e)
    {
        if (Node == null || Group == null) return;
        if (Group.Nodes.SelectMany(n => n.Choices).Any(c => c.TargetNodeLabel == Node.NodeLabel))
        { Status.Text = "Disconnect incoming responses first."; return; }
        if (MessageBox.Show(this,"Remove this node and its responses?", "Remove node", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            Group.Nodes.Remove(Node);
            ChangeGroup(sender,e);
        }
    }

    private void AddChoice(object sender, RoutedEventArgs e) => Add(false);
    private void AddSale(object sender, RoutedEventArgs e) => Add(true);
    private void Add(bool sale)
    {
        if (Node == null) { Status.Text = "Select a node first."; return; }
        var keys = npc.DialogueContainers.SelectMany(g => g.Nodes).SelectMany(n => n.Choices).Select(c => c.ChoiceLabel).ToHashSet();
        int i = 1;
        while (keys.Contains($"REPLY_{i}")) i++;
        Node.Choices.Add(new() { ChoiceLabel = $"REPLY_{i}", ChoiceText = sale ? "Buy" : "Continue", SaleItem = sale ? "item_id" : "" });
    }

    private void EndBranch(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is NpcDialogueChoiceBlueprint choice)
            choice.TargetNodeLabel = "";
    }

    private void RemoveChoice(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is NpcDialogueChoiceBlueprint c)
        {
            Node?.Choices.Remove(c);
            Replies.Children.Clear();
        }
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        stock.Clear();
        Start(sender,e);
    }

    private void Start(object sender, RoutedEventArgs e)
    {
        Status.Text = "";
        Replies.Children.Clear();
        if (NpcCodeGenerator.StudioErrors(npc).FirstOrDefault() is string error)
        { Line.Text = error; return; }
        Render("ENTRY");
    }

    private void Render(string label)
    {
        Replies.Children.Clear();
        var node = Group?.Nodes.FirstOrDefault(n => n.NodeLabel == label);
        Line.Text = label.Length == 0 ? "Conversation ended." : node?.NodeText ?? $"Missing node {label}";
        if (node == null || label.Length == 0) return;
        foreach (var c in node.Choices)
        {
            var button = new Button { Content = new System.Windows.Controls.TextBlock {
                Text = NpcCodeGenerator.ChoiceCaption(c), TextWrapping = TextWrapping.Wrap } };
            button.SetResourceReference(StyleProperty, "BaseButtonStyle");
            button.Margin = new Thickness(4);
            button.Click += (_,_) => Choose(c);
            Replies.Children.Add(button);
        }
    }

    private void Choose(NpcDialogueChoiceBlueprint c)
    {
        if (!int.TryParse(Hour.Text,out var hour) || hour is < 0 or > 23 ||
            !int.TryParse(Day.Text,out var day) || day < 0 ||
            !int.TryParse(Bond.Text,out var bond) || bond is < 0 or > 100 ||
            !int.TryParse(XP.Text,out var xp) || xp < 0 ||
            !int.TryParse(Cash.Text,out var cash) || cash < 0)
        { Status.Text = "Check simulator values."; return; }
        Status.Text = "";
        if (bond < c.MinRelationship) Status.Text = $"Requires {c.MinRelationship}% relationship.";
        else if (xp < Math.Max(c.MinXP,c.IsSale ? npc.ShopXP : 0)) Status.Text = "Insufficient reputation.";
        else if (c.IsSale && !npc.IsOpen(hour)) Status.Text = "Shop closed.";
        if (Status.Text.Length > 0) { Render(""); return; }
        if (c.IsSale)
        {
            if (!stock.TryGetValue(c,out var state) || day < state.Day || day - state.Day >= c.RestockDays)
                stock[c] = state = (day,c.Stock);
            if (state.Left <= 0) { Status.Text = "Sold out."; Render(""); return; }
            if (cash < c.Price) { Status.Text = "Not enough cash."; Render(""); return; }
            stock[c] = (state.Day,state.Left - 1);
            Cash.Text = (cash - c.Price).ToString();
            Status.Text = $"Simulated pickup · {c.SaleItem} · {state.Left - 1} left";
        }
        Render(c.TargetNodeLabel);
    }
}
