namespace PosServerApp.Models
{
    public class ProductView
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = "";
        public decimal RetailPrice { get; set; }
        public int QuantityOnHand { get; set; } // Add stock property for POS
    }
}
