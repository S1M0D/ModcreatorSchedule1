namespace Schedule1ModdingTool.Models;

public partial class NpcBlueprint
{
        private string _PortraitBase64 = "";
        public string PortraitBase64 { get => _PortraitBase64; set => SetProperty(ref _PortraitBase64, value ?? ""); }
        private int _OpenHour = 0;
        public int OpenHour { get => _OpenHour; set => SetProperty(ref _OpenHour, value); }
        private int _CloseHour = 0;
        public int CloseHour { get => _CloseHour; set => SetProperty(ref _CloseHour, value); }
        private int _ShopXP = 0;
        public int ShopXP { get => _ShopXP; set => SetProperty(ref _ShopXP, value); }

    public bool IsOpen(int hour) => OpenHour == CloseHour ||
        (OpenHour < CloseHour ? hour >= OpenHour && hour < CloseHour : hour >= OpenHour || hour < CloseHour);
}

public partial class NpcDialogueChoiceBlueprint
{
        private int _MinRelationship = 0;
        public int MinRelationship { get => _MinRelationship; set => SetProperty(ref _MinRelationship, value); }
        private int _MinXP = 0;
        public int MinXP { get => _MinXP; set => SetProperty(ref _MinXP, value); }
        private string _SaleItem = "";
        public string SaleItem { get => _SaleItem; set => SetProperty(ref _SaleItem, value ?? ""); }
        private int _Price = 1;
        public int Price { get => _Price; set => SetProperty(ref _Price, value); }
        private int _Stock = 1;
        public int Stock { get => _Stock; set => SetProperty(ref _Stock, value); }
        private int _RestockDays = 1;
        public int RestockDays { get => _RestockDays; set => SetProperty(ref _RestockDays, value); }

    internal bool IsSale => !string.IsNullOrWhiteSpace(SaleItem);
    internal bool HasRule => IsSale || MinRelationship != 0 || MinXP != 0;
}
