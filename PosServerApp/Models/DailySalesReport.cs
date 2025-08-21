namespace PosServerApp.Models
{
    public class DailySalesReport
    {
        public DateTime SaleDate { get; set; }
        public decimal TotalQuantity { get; set; }    // decimal, not int
        public decimal TotalAmount { get; set; }
    }
}