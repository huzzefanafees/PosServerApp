namespace PosServerApp.Models
{
    public class Product
    {
        public int ProductId { get; set; }
        public string SKU { get; set; } = string.Empty;
        public string Barcode { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public decimal RetailPrice { get; set; }
        public decimal StandardCost { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
