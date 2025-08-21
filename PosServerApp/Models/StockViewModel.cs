namespace PosServerApp.Models
{
    public class StockViewModel
    {
        public string ProductName { get; set; } = "";
        public string SKU { get; set; } = "";
        public string WarehouseName { get; set; } = "";
        public int QuantityOnHand { get; set; }
    }
}
