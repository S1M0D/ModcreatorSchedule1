using Schedule1ModdingTool.Models;
using Schedule1ModdingTool.Services.CodeGeneration.Abstractions;
using Schedule1ModdingTool.Services.CodeGeneration.Builders;
using Schedule1ModdingTool.Services.CodeGeneration.Common;

namespace Schedule1ModdingTool.Services.CodeGeneration.Npc;

public partial class NpcCodeGenerator
{
    internal static string ChoiceCaption(NpcDialogueChoiceBlueprint c) =>
        c.IsSale ? $"{c.ChoiceText}  [{c.SaleItem} · ${c.Price}]" : c.ChoiceText;

    internal static IEnumerable<string> StudioErrors(NpcBlueprint npc)
    {
        if (npc.OpenHour is < 0 or > 23 || npc.CloseHour is < 0 or > 23 || npc.ShopXP < 0)
            yield return "Vendor hours must be 0–23 and XP cannot be negative.";
        foreach (var group in npc.DialogueContainers)
        {
            if (!group.Nodes.SelectMany(n => n.Choices).Any(c => c.HasRule)) continue;
            var labels = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in group.Nodes)
                if (string.IsNullOrWhiteSpace(node.NodeLabel) || !labels.Add(node.NodeLabel) ||
                    node.NodeLabel.StartsWith("__Studio", StringComparison.OrdinalIgnoreCase))
                    yield return $"{group.Name} needs unique node labels outside the __Studio prefix.";
            foreach (var c in group.Nodes.SelectMany(n => n.Choices))
            {
                if (c.IsSale && c.SaleItem.Trim() == "item_id")
                    yield return $"Enter a registered item ID for {c.ChoiceLabel}.";
                if (c.MinRelationship is < 0 or > 100 || c.MinXP < 0 ||
                    c.IsSale && (c.Price is < 1 or > 10000000 || c.Stock < 1 || c.RestockDays < 1))
                    yield return $"Invalid requirements or stock for {c.ChoiceLabel}.";
                if (c.HasRule && c.TargetNodeLabel.Length > 0 && !labels.Contains(c.TargetNodeLabel))
                    yield return $"Unknown destination for {c.ChoiceLabel}.";
                if (c.HasRule && npc.DialogueCallbacks.Any(x => x.CallbackType == NpcDialogueCallbackType.ChoiceSelected && x.MatchKey == c.ChoiceLabel))
                    yield return $"Move callbacks from guarded choice {c.ChoiceLabel} to its success node.";
            }
        }
    }

    private static Dictionary<NpcDialogueChoiceBlueprint,string> EmitStudioRules(ICodeBuilder b, NpcBlueprint npc)
    {
        var gates = new Dictionary<NpcDialogueChoiceBlueprint,string>();
        foreach (var group in npc.DialogueContainers)
        foreach (var c in group.Nodes.SelectMany(n => n.Choices).Where(x => x.HasRule))
        {
            var key = "__Studio" + gates.Count;
            gates.Add(c, key);
            if (c.IsSale)
            {
                b.AppendLine($"private int {key}Day = -1;");
                b.AppendLine($"private int {key}Left;");
            }
            b.OpenBlock($"private void {key}()");
            void Reject(string condition, string message) =>
                b.AppendLine($"if ({condition}) {{ Dialogue.End(); Dialogue.ShowWorldText(\"{message}\", 4f); return; }}");
            if (c.MinRelationship > 0)
                Reject($"Relationship.Normalized * 100f < {c.MinRelationship}", $"Requires {c.MinRelationship}% relationship.");
            int xp = Math.Max(c.MinXP, c.IsSale ? npc.ShopXP : 0);
            if (xp > 0) Reject($"S1API.Leveling.LevelManager.TotalXP < {xp}", $"Requires {xp} XP.");
            if (c.IsSale)
            {
                if (npc.OpenHour != npc.CloseHour)
                {
                    b.AppendLine("int hour = S1API.GameTime.TimeManager.CurrentTime / 100 % 24;");
                    var op = npc.OpenHour < npc.CloseHour ? "||" : "&&";
                    Reject($"hour < {npc.OpenHour} {op} hour >= {npc.CloseHour}", "Shop closed.");
                }
                b.AppendLine("int day = S1API.GameTime.TimeManager.ElapsedDays;");
                b.AppendLine($"if ({key}Day < 0 || day < {key}Day || day - {key}Day >= {c.RestockDays}) {{ {key}Day = day; {key}Left = {c.Stock}; }}");
                Reject($"{key}Left <= 0", "Sold out.");
                Reject($"S1API.Money.Money.GetCashBalance() < {c.Price}f", "Not enough cash.");
                b.AppendLine($"var item = S1API.Items.ItemManager.GetItemDefinition(\"{CodeFormatter.EscapeString(c.SaleItem.Trim())}\")?.CreateInstance(1);");
                b.AppendLine("var drop = S1API.DeadDrops.DeadDropManager.GetClosest(Position, true);");
                Reject("item == null || drop?.Storage == null || !drop.IsEmpty || !drop.Storage.CanItemFit(item, 1)", "Item or pickup unavailable.");
                b.AppendLine("drop.Storage.AddItem(item);");
                Reject("drop.IsEmpty", "Pickup failed.");
                b.AppendLine($"{key}Left--;");
                b.AppendLine($"S1API.Money.Money.ChangeCashBalance(-{c.Price}f, true, true);");
                b.AppendLine("Dialogue.ShowWorldText(\"Collect from \" + drop.Name + \" · \" + drop.Description, 8f);");
            }
            if (string.IsNullOrWhiteSpace(c.TargetNodeLabel)) b.AppendLine("Dialogue.End();");
            else b.AppendLine($"if (!Dialogue.JumpTo(\"{CodeFormatter.EscapeString(group.Name)}\", \"{CodeFormatter.EscapeString(c.TargetNodeLabel)}\", true)) Dialogue.End();");
            b.CloseBlock();
        }
        return gates;
    }
}
