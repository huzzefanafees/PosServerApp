namespace PosServerApp.Models
{
    public class SaleDto
    {
        public long SaleId { get; set; } // Changed to long
        public string? SaleReference { get; set; }
        public long? SessionId { get; set; } // Changed to long?
        public int? RegisterId { get; set; }
        public int? CustomerId { get; set; }
        public DateTime SaleDate { get; set; } = DateTime.UtcNow;
        public decimal SubTotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public int WarehouseId { get; set; } // <-- Added for warehouse selection
        public List<SaleLineDto> Lines { get; set; } = new();
        public List<PaymentDto> Payments { get; set; } = new();
    }

    public class SaleLineDto
    {
        public int ProductId { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineDiscountAmount { get; set; }
        public decimal LineTaxAmount { get; set; }
        public decimal? UnitCost { get; set; }
        public int? WarehouseId { get; set; }
    }

    public class PaymentDto
    {
        public int PaymentMethodId { get; set; }
        public decimal Amount { get; set; }
        public string? CardRef { get; set; }
        public string? PaymentProvider { get; set; }
    }
}
