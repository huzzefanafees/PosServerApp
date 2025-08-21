namespace PosServerApp.Models
{
    public class Warehouse
    {
        public int WarehouseId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public bool IsMain { get; set; }
    }
}