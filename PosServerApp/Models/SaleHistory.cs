namespace PosServerApp.Models
{
    public class SaleHistory
    {
        public int SaleId { get; set; }
        public DateTime SaleDate { get; set; }
        public decimal TotalAmount { get; set; }
        public string PaymentMethod { get; set; } = "Cash";
        public string UserName { get; set; } // optional (if you add users later)
    }
}
